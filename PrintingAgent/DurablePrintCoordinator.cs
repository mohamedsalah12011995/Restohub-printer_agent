using System;
using System.Threading;
using System.Threading.Tasks;

namespace PrintingAgent
{
    public enum DurablePrintOutcome { Printed, Failed }

    public class DurableExecutionResult
    {
        public DurablePrintOutcome Outcome { get; set; }
        public bool WhatsAppPending { get; set; }
        public string Error { get; set; }
        public static DurableExecutionResult Printed(bool whatsAppPending) =>
            new DurableExecutionResult { Outcome = DurablePrintOutcome.Printed, WhatsAppPending = whatsAppPending };
        public static DurableExecutionResult Failed(string error) =>
            new DurableExecutionResult { Outcome = DurablePrintOutcome.Failed, Error = error };
    }

    /// <summary>
    /// Reconciliation loop logic, independent of WinForms/RDLC so it can be
    /// behavior-tested. Wake-ups only trigger this; claim is the truth.
    /// Sequential processing serializes each printer/department and honors
    /// queue priority ordering (kitchen before receipt).
    /// </summary>
    public class DurablePrintCoordinator
    {
        private readonly DurablePrintQueue _queue;
        private readonly IDurablePrintApi _api;
        private readonly Func<LocalPrintJob, CancellationToken, Task<DurableExecutionResult>> _execute;
        private readonly Func<LocalPrintJob, CancellationToken, Task<bool>> _sendWhatsApp;
        private readonly Action<string, string> _log;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

        public DurablePrintCoordinator(DurablePrintQueue queue, IDurablePrintApi api,
            Func<LocalPrintJob, CancellationToken, Task<DurableExecutionResult>> execute,
            Func<LocalPrintJob, CancellationToken, Task<bool>> sendWhatsApp = null,
            Action<string, string> log = null)
        {
            _queue = queue; _api = api; _execute = execute;
            _sendWhatsApp = sendWhatsApp; _log = log ?? ((a, b) => { });
        }

        public async Task ReconcileAsync(CancellationToken ct)
        {
            if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false)) return;
            try
            {
                // ACK/WhatsApp recovery first: these must never reprint.
                foreach (var job in _queue.Due(DateTime.UtcNow))
                    await ProcessAsync(job, ct).ConfigureAwait(false);

                var claim = await _api.ClaimAsync(10, ct).ConfigureAwait(false);
                foreach (var job in claim?.Jobs ?? new System.Collections.Generic.List<DurablePrintJob>())
                    _queue.UpsertClaimed(job, DateTime.UtcNow);

                foreach (var job in _queue.Due(DateTime.UtcNow))
                    await ProcessAsync(job, ct).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        private async Task ProcessAsync(LocalPrintJob local, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            if (local.State == LocalPrintStates.PrintedPendingAck)
            {
                await AckPrintedAsync(local, ct).ConfigureAwait(false);
                return;
            }
            if (local.State == LocalPrintStates.PrintedAcked)
            {
                await FinishWhatsAppAsync(local, ct).ConfigureAwait(false);
                return;
            }
            if (local.Job.LeaseExpiresAtUtc.HasValue && local.Job.LeaseExpiresAtUtc.Value <= now)
            {
                // Another agent may reclaim it; do not print on a stale lease.
                _queue.Transition(local.Job.Id, LocalPrintStates.Superseded, now,
                    "Lease expired before printing; awaiting fresh claim.");
                _log("DurablePrint", "Lease expired before print for job " + local.Job.Id);
                return;
            }

            var lease = _queue.LeaseToken(local);
            try
            {
                await _api.AckAsync(local.Job.Id, lease, "Received", null, ct).ConfigureAwait(false);
            }
            catch (DurablePrintApiException ex) when (ex.IsConflict)
            {
                _queue.Transition(local.Job.Id, LocalPrintStates.Superseded, DateTime.UtcNow,
                    "Claim conflict; another agent owns the lease.");
                return;
            }
            _queue.Transition(local.Job.Id, LocalPrintStates.Received, DateTime.UtcNow);

            DurableExecutionResult result;
            _queue.Transition(local.Job.Id, LocalPrintStates.Printing, DateTime.UtcNow);
            try { await _api.AckAsync(local.Job.Id, lease, "Printing", null, ct).ConfigureAwait(false); }
            catch (DurablePrintApiException ex) when (ex.IsConflict)
            {
                _queue.Transition(local.Job.Id, LocalPrintStates.Superseded, DateTime.UtcNow,
                    "Lease lost before printing.");
                return;
            }
            catch (Exception ex) { _log("DurablePrint", "Printing ACK failed: " + ex.Message); }

            try { result = await _execute(local, ct).ConfigureAwait(false); }
            catch (Exception ex) { result = DurableExecutionResult.Failed(ex.Message); }

            if (result.Outcome != DurablePrintOutcome.Printed)
            {
                try
                {
                    var failed = await _api.AckAsync(local.Job.Id, lease, "Failed",
                        result.Error ?? "Printer failed", ct).ConfigureAwait(false);
                    var dead = string.Equals(failed?.Status, "DeadLetter", StringComparison.OrdinalIgnoreCase);
                    _queue.Transition(local.Job.Id,
                        dead ? LocalPrintStates.DeadLetter : LocalPrintStates.Failed,
                        DateTime.UtcNow, result.Error,
                        dead ? (DateTime?)null : DateTime.UtcNow.AddSeconds(30));
                }
                catch (Exception ex)
                {
                    _queue.Transition(local.Job.Id, LocalPrintStates.Failed, DateTime.UtcNow,
                        "Failed ACK error: " + ex.Message, DateTime.UtcNow.AddSeconds(30));
                }
                return;
            }

            // Socket/spool acceptance is recorded before terminal Printed.
            try { await _api.AckAsync(local.Job.Id, lease, "Spooled", null, ct).ConfigureAwait(false); }
            catch (Exception ex) { _log("DurablePrint", "Spooled ACK failed: " + ex.Message); }
            _queue.Transition(local.Job.Id, LocalPrintStates.PrintedPendingAck, DateTime.UtcNow,
                whatsAppPending: result.WhatsAppPending);
            local.State = LocalPrintStates.PrintedPendingAck;
            local.WhatsAppPending = result.WhatsAppPending;
            await AckPrintedAsync(local, ct).ConfigureAwait(false);
        }

        private async Task AckPrintedAsync(LocalPrintJob local, CancellationToken ct)
        {
            try
            {
                await _api.AckAsync(local.Job.Id, _queue.LeaseToken(local), "Printed", null, ct)
                    .ConfigureAwait(false);
            }
            catch (DurablePrintApiException ex) when (ex.IsConflict)
            {
                // Paper already exited but lease was reclaimed. Keep visible;
                // never reprint automatically.
                _queue.Transition(local.Job.Id, LocalPrintStates.Ambiguous, DateTime.UtcNow,
                    "Printed ACK conflict after printing; manual reconciliation required.");
                return;
            }
            catch (Exception ex)
            {
                _queue.Transition(local.Job.Id, LocalPrintStates.PrintedPendingAck, DateTime.UtcNow,
                    "Printed ACK pending: " + ex.Message, DateTime.UtcNow.AddSeconds(15),
                    local.WhatsAppPending);
                return;
            }
            _queue.Transition(local.Job.Id, LocalPrintStates.PrintedAcked, DateTime.UtcNow,
                whatsAppPending: local.WhatsAppPending);
            local.State = LocalPrintStates.PrintedAcked;
            await FinishWhatsAppAsync(local, ct).ConfigureAwait(false);
        }

        private async Task FinishWhatsAppAsync(LocalPrintJob local, CancellationToken ct)
        {
            if (local.WhatsAppPending && _sendWhatsApp != null)
            {
                var sent = false;
                try { sent = await _sendWhatsApp(local, ct).ConfigureAwait(false); }
                catch (Exception ex) { _log("DurablePrint", "WhatsApp failed: " + ex.Message); }
                if (!sent)
                {
                    _queue.Transition(local.Job.Id, LocalPrintStates.PrintedAcked, DateTime.UtcNow,
                        "WhatsApp pending", DateTime.UtcNow.AddSeconds(30), true);
                    return;
                }
                _queue.MarkWhatsAppSent(local.Job.Id, DateTime.UtcNow);
            }
            _queue.RemoveCompleted(local.Job.Id);
        }
    }
}
