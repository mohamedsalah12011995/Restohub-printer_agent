using System;
using System.Threading;
using System.Threading.Tasks;
using PrintingAgent.Models;

namespace PrintingAgent.Printing
{
    public interface IPrintExecutor
    {
        Task<bool> PrintAsync(PrintRecord job, byte[] logoBytes, CancellationToken cancellationToken);
    }

    public interface IPrintStatusClient
    {
        Task<bool> SetPrintedAsync(OrderRDLC printData, CancellationToken cancellationToken);
    }

    public interface IPrintJobObserver
    {
        Task OnPrintSucceededAsync(
            PersistedPrintJob job,
            PersistedPrintRecord record,
            CancellationToken cancellationToken);

        void OnPrintFailed(
            PersistedPrintJob job,
            PersistedPrintRecord record,
            string error,
            bool finalAttempt);

        void OnPrintAmbiguous(
            PersistedPrintJob job,
            PersistedPrintRecord record,
            string error);
    }

    /// <summary>
    /// Drives persisted print records through printing, post-print notification and
    /// backend status synchronization. Printing never calls the backend, so an order
    /// that was already accepted can still be printed while the agent is offline.
    /// </summary>
    public sealed class PrintJobCoordinator : IDisposable
    {
        private readonly PrintJobStore _store;
        private readonly IPrintExecutor _executor;
        private readonly IPrintStatusClient _statusClient;
        private readonly IPrintJobObserver _observer;
        private readonly Action<string> _log;
        private readonly Func<DateTime> _utcNow;
        private readonly Func<bool> _isPaused;
        private readonly TimeSpan _idleDelay;
        private bool _lastPassHadSyncFailure;

        private readonly SemaphoreSlim _wakeup = new SemaphoreSlim(0);
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private Task _loop;

        public PrintJobCoordinator(
            PrintJobStore store,
            IPrintExecutor executor,
            IPrintStatusClient statusClient,
            IPrintJobObserver observer = null,
            Action<string> log = null,
            Func<DateTime> utcNow = null,
            TimeSpan? idleDelay = null,
            Func<bool> isPaused = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _executor = executor ?? throw new ArgumentNullException(nameof(executor));
            _statusClient = statusClient ?? throw new ArgumentNullException(nameof(statusClient));
            _observer = observer;
            _log = log;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _idleDelay = idleDelay ?? TimeSpan.FromSeconds(15);
            _isPaused = isPaused;
        }

        public void Start()
        {
            if (_loop != null)
                return;

            _loop = Task.Run(() => RunAsync(_cts.Token));
        }

        public void Notify()
        {
            try
            {
                if (_wakeup.CurrentCount == 0)
                    _wakeup.Release();
            }
            catch (ObjectDisposedException)
            {
                // The agent is shutting down.
            }
        }

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var worked = await ProcessDueAsync(_utcNow(), cancellationToken).ConfigureAwait(false);
                    if (!worked || _lastPassHadSyncFailure)
                        await _wakeup.WaitAsync(_idleDelay, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log?.Invoke("Print queue worker error: " + ex);
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// Processes everything that is due at the supplied instant. Exposed for tests;
        /// the production loop calls it with the current UTC time.
        /// </summary>
        public async Task<bool> ProcessDueAsync(DateTime nowUtc, CancellationToken cancellationToken = default(CancellationToken))
        {
            _lastPassHadSyncFailure = false;
            var worked = false;

            // Outcomes that need operator attention must be surfaced even while
            // printing is paused, including after a restart when FailedPrints was lost.
            foreach (var due in _store.GetUnreportedAmbiguous())
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReportAmbiguous(due);
                worked = true;
            }

            foreach (var due in _store.GetUnreportedFailures())
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReportFailed(due);
                worked = true;
            }

            if (IsPaused())
                return worked;

            foreach (var due in _store.GetDuePrintRecords(nowUtc))
            {
                if (IsPaused())
                    break;

                cancellationToken.ThrowIfCancellationRequested();
                await ProcessPrintAsync(due, nowUtc, cancellationToken).ConfigureAwait(false);
                worked = true;
            }

            // A print attempt in this pass can create a new ambiguous or final-failed
            // outcome. Surface it immediately as well; the reported flags prevent
            // duplicates.
            foreach (var due in _store.GetUnreportedAmbiguous())
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReportAmbiguous(due);
                worked = true;
            }

            foreach (var due in _store.GetUnreportedFailures())
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReportFailed(due);
                worked = true;
            }

            foreach (var due in _store.GetPendingNotifications())
            {
                if (IsPaused())
                    break;

                cancellationToken.ThrowIfCancellationRequested();
                await NotifyAsync(due, cancellationToken).ConfigureAwait(false);
                worked = true;
            }

            foreach (var due in _store.GetDueSyncRecords(nowUtc))
            {
                if (IsPaused())
                    break;

                cancellationToken.ThrowIfCancellationRequested();
                var synced = await SyncStatusAsync(due, nowUtc, cancellationToken).ConfigureAwait(false);
                worked = true;

                // A failing status endpoint must not hold up printing of new orders.
                // The failed record is already scheduled for a later retry.
                if (!synced)
                {
                    _lastPassHadSyncFailure = true;
                    break;
                }
            }

            return worked;
        }

        private bool IsPaused()
        {
            return _isPaused != null && _isPaused();
        }

        private async Task ProcessPrintAsync(
            DuePrintRecord due,
            DateTime nowUtc,
            CancellationToken cancellationToken)
        {
            var job = due.Job;
            var record = due.Record;

            _store.MarkPrinting(job.JobId, record.RecordId, nowUtc);
            _log?.Invoke($"Printing order #{job.OrderId} on {DescribePrinter(record)} (attempt {record.PrintAttempts}).");

            var success = false;
            string error = null;

            try
            {
                success = await _executor
                    .PrintAsync(record.Job, due.LogoBytes, cancellationToken)
                    .ConfigureAwait(false);

                if (!success && string.IsNullOrWhiteSpace(error))
                    error = "The printer did not accept the job.";
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (PrintOutcomeUnknownException ex)
            {
                MarkAmbiguous(job, record, ex.InnerException == null ? ex.Message : ex.Message + " " + ex.InnerException.Message, nowUtc);
                _log?.Invoke($"Order #{job.OrderId} on {DescribePrinter(record)} has an unknown physical outcome; automatic retry is disabled.");
                return;
            }
            catch (Exception ex)
            {
                // The production executor only throws other exceptions before the
                // transport starts writing bytes. Those are safe to retry.
                error = ex.Message;
            }

            if (!success)
            {
                try
                {
                    _store.MarkPrintFailed(job.JobId, record.RecordId, error, nowUtc);
                }
                catch (Exception ex)
                {
                    _log?.Invoke($"Could not persist print failure for order #{job.OrderId}: {ex}");
                    return;
                }

                _log?.Invoke($"Order #{job.OrderId} on {DescribePrinter(record)} failed: {error}");

                // Final failures are surfaced by the unreported-failure pass below;
                // that same persistent flag makes them visible after a restart.
                if (record.State != PrintRecordState.Failed)
                {
                    try
                    {
                        _observer?.OnPrintFailed(job, record, error, false);
                    }
                    catch (Exception ex)
                    {
                        _log?.Invoke("Print observer error: " + ex);
                    }
                }

                return;
            }

            try
            {
                _store.MarkPrinted(job.JobId, record.RecordId, nowUtc);
            }
            catch (Exception ex)
            {
                // Bytes were already accepted by the printer. Never turn a failed
                // persistence operation into an automatic reprint.
                var message =
                    "The printer accepted the document, but the Printed state could not be persisted. " +
                    "Automatic retry is disabled because the receipt may already exist. " + ex.Message;
                MarkAmbiguous(job, record, message, nowUtc);
                _log?.Invoke($"Order #{job.OrderId} on {DescribePrinter(record)}: {message}");
                return;
            }

            // Post-print notification and backend synchronization are deliberately
            // deferred to the separate loops in ProcessDueAsync. A slow or unavailable
            // backend must not delay printing the remaining recovered jobs.
        }

        private void MarkAmbiguous(
            PersistedPrintJob job,
            PersistedPrintRecord record,
            string error,
            DateTime nowUtc)
        {
            try
            {
                _store.MarkPrintAmbiguous(job.JobId, record.RecordId, error, nowUtc);
            }
            catch (Exception ex)
            {
                _log?.Invoke(
                    $"Could not persist ambiguous print outcome for order #{job.OrderId} on {DescribePrinter(record)}: {ex.Message}. " +
                    "The persisted state will be treated as ambiguous after restart.");
            }
        }

        private void ReportAmbiguous(DuePrintRecord due)
        {
            var job = due.Job;
            var record = due.Record;

            // The operator may have retried or resolved this record after the due
            // list was captured. Do not add a stale local Log entry in that case.
            if (record.State != PrintRecordState.Ambiguous || record.AmbiguityReported)
                return;

            try
            {
                _observer?.OnPrintAmbiguous(job, record, record.LastPrintError);
            }
            catch (Exception ex)
            {
                _log?.Invoke("Ambiguous print observer error: " + ex);
            }

            try
            {
                _store.MarkAmbiguityReported(job.JobId, record.RecordId);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Could not mark ambiguous outcome as reported for order #{job.OrderId}: {ex.Message}");
            }
        }

        private void ReportFailed(DuePrintRecord due)
        {
            var job = due.Job;
            var record = due.Record;

            if (record.State != PrintRecordState.Failed || record.FailureReported)
                return;

            try
            {
                _observer?.OnPrintFailed(job, record, record.LastPrintError, true);
            }
            catch (Exception ex)
            {
                _log?.Invoke("Print failure observer error: " + ex);
            }

            try
            {
                _store.MarkFailureReported(job.JobId, record.RecordId);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Could not mark print failure as reported for order #{job.OrderId}: {ex.Message}");
            }
        }

        private async Task NotifyAsync(DuePrintRecord due, CancellationToken cancellationToken)
        {
            var job = due.Job;
            var record = due.Record;

            if (record.NotificationAttempted)
                return;

            // Marked before invoking the observer so a restart cannot send the same
            // notification twice. Notification delivery itself is best effort.
            _store.MarkNotificationAttempted(job.JobId, record.RecordId);

            if (_observer == null)
                return;

            try
            {
                await _observer
                    .OnPrintSucceededAsync(job, record, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log?.Invoke("Print observer error: " + ex);
            }
        }

        private async Task<bool> SyncStatusAsync(
            DuePrintRecord due,
            DateTime nowUtc,
            CancellationToken cancellationToken)
        {
            var job = due.Job;
            var record = due.Record;

            if (record.StatusSynced)
                return true;

            var synced = false;
            string error = null;

            try
            {
                var printData = record.Job?.PrintData;
                if (printData == null)
                    throw new InvalidOperationException("The persisted print record does not contain order data.");

                synced = await _statusClient
                    .SetPrintedAsync(printData, cancellationToken)
                    .ConfigureAwait(false);

                if (!synced)
                    error = "The backend did not confirm the printed-items update.";
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            if (synced)
            {
                _store.MarkStatusSynced(job.JobId, record.RecordId);
                _log?.Invoke($"Order #{job.OrderId} printed items synced with the backend.");
                return true;
            }

            _store.MarkStatusSyncFailed(job.JobId, record.RecordId, error, nowUtc);
            _log?.Invoke($"Order #{job.OrderId} printed, but status sync failed: {error}");
            return false;
        }

        private static string DescribePrinter(PersistedPrintRecord record)
        {
            var printer = record?.Job?.Printer;
            if (printer == null)
                return "unknown printer";

            return string.IsNullOrWhiteSpace(printer.Name)
                ? printer.IPAddress ?? "unknown printer"
                : printer.Name;
        }

        public void Dispose()
        {
            _cts.Cancel();
            Notify();
        }
    }
}
