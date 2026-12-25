using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PrintingAgent
{
    public enum DurablePrintOutcome { Printed, Failed, Ambiguous }

    public class DurableExecutionResult
    {
        public DurablePrintOutcome Outcome { get; set; }
        public bool WhatsAppPending { get; set; }
        public string Error { get; set; }
        public static DurableExecutionResult Printed(bool whatsAppPending) =>
            new DurableExecutionResult { Outcome = DurablePrintOutcome.Printed, WhatsAppPending = whatsAppPending };
        public static DurableExecutionResult Failed(string error) =>
            new DurableExecutionResult { Outcome = DurablePrintOutcome.Failed, Error = error };
        public static DurableExecutionResult Ambiguous(string error) =>
            new DurableExecutionResult { Outcome = DurablePrintOutcome.Ambiguous, Error = error };
    }

    public class DurableExecutionContext
    {
        public Func<Task> MarkPaperStarted { get; set; }
        public CancellationToken CancellationToken { get; set; }
        public bool PaperStartedAckConflict { get; set; }
        public Exception PaperStartedAckException { get; set; }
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
        private readonly Func<LocalPrintJob, DurableExecutionContext, Task<DurableExecutionResult>> _execute;
        private readonly Func<LocalPrintJob, CancellationToken, Task<bool>> _sendWhatsApp;
        private readonly Action<string, string> _log;
        private readonly TimeSpan? _leaseRenewalInterval;
        private readonly ServerClock _serverClock;
        private readonly bool _requirePaperStartedAck;
        private readonly Action<string> _claimRejected;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private int _rejectedClaimCount;
        public int RejectedClaimCount => Volatile.Read(ref _rejectedClaimCount);
        public string LastRejectedClaimReason { get; private set; }
        public string LastOperatorRefusalReason { get; private set; }
        // Bounded dedupe for routine claim re-offers (job|reason -> first
        // signalled UTC). Capped so a long-running agent cannot grow it
        // without limit; entries also expire after a day.
        private readonly System.Collections.Generic.Dictionary<string, DateTime>
            _routineRejectionLogged =
                new System.Collections.Generic.Dictionary<string, DateTime>();
        private const int MaxRoutineRejectionEntries = 512;

        public DurablePrintCoordinator(DurablePrintQueue queue, IDurablePrintApi api,
            Func<LocalPrintJob, DurableExecutionContext, Task<DurableExecutionResult>> execute,
            Func<LocalPrintJob, CancellationToken, Task<bool>> sendWhatsApp = null,
            Action<string, string> log = null, TimeSpan? leaseRenewalInterval = null,
            ServerClock serverClock = null, bool requirePaperStartedAck = true,
            Action<string> claimRejected = null)
        {
            _queue = queue; _api = api; _execute = execute;
            _sendWhatsApp = sendWhatsApp; _log = log ?? ((a, b) => { });
            _leaseRenewalInterval = leaseRenewalInterval;
            _serverClock = serverClock ?? new ServerClock();
            _requirePaperStartedAck = requirePaperStartedAck;
            _claimRejected = claimRejected;
        }

        public async Task ReconcileAsync(CancellationToken ct)
        {
            if (_queue.IsCorrupt)
                throw new InvalidOperationException(
                    "Local print queue is corrupt and quarantined; claim/printing are blocked.");
            if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false)) return;
            try
            {
                var pruned = _queue.PruneTerminal(DateTime.UtcNow);
                if (pruned > 0) _log("DurablePrint", "Pruned " + pruned + " terminal local print job(s).");
                // ACK/WhatsApp recovery first: these must never reprint.
                foreach (var job in _queue.Due(DateTime.UtcNow))
                    await ProcessSafelyAsync(job, ct).ConfigureAwait(false);

                var claim = await _api.ClaimAsync(10, ct).ConfigureAwait(false);
                if (claim?.ServerTimeUtc.HasValue == true)
                    _serverClock.Update(claim.ServerTimeUtc.Value, DateTime.UtcNow);
                foreach (var job in claim?.Jobs ?? new System.Collections.Generic.List<DurablePrintJob>())
                {
                    try
                    {
                        if (!_queue.TryUpsertClaimed(job, DateTime.UtcNow, out var reason))
                        {
                            LastRejectedClaimReason = reason;
                            if (reason == "ambiguous-same-attempt" ||
                                reason == "already-printed-locally")
                            {
                                // Routine re-offers: Ambiguous fencing every
                                // poll, or a printed job awaiting WhatsApp.
                                // Log once per job+reason; already-printed
                                // signals counter/tray only on first sight,
                                // ambiguous never does, so the real
                                // claim-rejected signal stays credible.
                                if (ShouldSignalRoutineRejection(job.Id, reason))
                                {
                                    _log("DurablePrint", "Claim held locally: job=" +
                                        job.Id + ", order=" + job.OrderId +
                                        ", reason=" + reason +
                                        "; further identical polls are not signalled.");
                                    if (reason == "already-printed-locally")
                                    {
                                        Interlocked.Increment(ref _rejectedClaimCount);
                                        _claimRejected?.Invoke(reason);
                                    }
                                }
                            }
                            else
                            {
                                var count = Interlocked.Increment(ref _rejectedClaimCount);
                                _log("DurablePrint", "Claimed job rejected locally: job=" +
                                    job.Id + ", order=" + job.OrderId + ", reason=" + reason +
                                    ", rejectedClaims=" + count + ".");
                                _claimRejected?.Invoke(reason);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        var count = Interlocked.Increment(ref _rejectedClaimCount);
                        LastRejectedClaimReason = "local-queue-error";
                        _log("DurablePrint", "Claimed job rejected locally: job=" +
                            job.Id + ", order=" + job.OrderId +
                            ", reason=local-queue-error, rejectedClaims=" + count +
                            ": " + ex.Message);
                        _claimRejected?.Invoke("local-queue-error");
                    }
                }

                foreach (var job in _queue.Due(DateTime.UtcNow))
                    await ProcessSafelyAsync(job, ct).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        private bool ShouldSignalRoutineRejection(Guid jobId, string reason)
        {
            lock (_routineRejectionLogged)
            {
                var now = DateTime.UtcNow;
                foreach (var stale in _routineRejectionLogged
                    .Where(x => now - x.Value > TimeSpan.FromDays(1))
                    .Select(x => x.Key).ToList())
                    _routineRejectionLogged.Remove(stale);
                var key = jobId + "|" + reason;
                if (_routineRejectionLogged.ContainsKey(key)) return false;
                if (_routineRejectionLogged.Count >= MaxRoutineRejectionEntries)
                {
                    var oldest = _routineRejectionLogged
                        .OrderBy(x => x.Value).First().Key;
                    _routineRejectionLogged.Remove(oldest);
                }
                _routineRejectionLogged[key] = now;
                return true;
            }
        }

        public async Task<bool> ResolveAmbiguousAsPrintedAsync(Guid jobId,
            string operatorName, string note, CancellationToken ct)
        {
            LastOperatorRefusalReason = null;
            if (!_queue.TryBeginOperatorResolution(jobId))
            {
                LastOperatorRefusalReason =
                    "Another operator action is already in progress for this job; wait and refresh.";
                return false;
            }
            try
            {
            var local = _queue.Get(jobId);
            if (local == null || local.State != LocalPrintStates.Ambiguous)
            { LastOperatorRefusalReason = "Selected job is not Ambiguous."; return false; }
            try
            {
            await _api.AckAsync(jobId, _queue.LeaseToken(local), "Printed",
                "Operator confirmed printed: " + note, ct, local.Job.PrintAttemptId, true)
                .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogAckFailure(local, "Printed", ex);
                LastOperatorRefusalReason =
                    "Mark-printed failed; job remains Ambiguous. Check connection/server and retry. " + ex.Message;
                return false;
            }
            if (!_queue.RecordOperatorResolution(jobId,
                "MarkedPrintedBy:" + operatorName, note,
                LocalPrintStates.PrintedAcked, DateTime.UtcNow, _sendWhatsApp != null))
                return false;
            local.State = LocalPrintStates.PrintedAcked;
            local.WhatsAppPending = _sendWhatsApp != null;
            await FinishWhatsAppAsync(local, ct).ConfigureAwait(false);
            return true;
            }
            finally { _queue.EndOperatorResolution(jobId); }
        }

        public async Task<bool> ReturnAmbiguousToServerAsync(Guid jobId,
            string operatorName, string note, CancellationToken ct,
            bool confirmDuplicateRisk = false)
        {
            LastOperatorRefusalReason = null;
            if (!_queue.TryBeginOperatorResolution(jobId))
            {
                LastOperatorRefusalReason =
                    "Another operator action is already in progress for this job; wait and refresh.";
                return false;
            }
            try
            {
            var local = _queue.Get(jobId);
            if (local == null || local.State != LocalPrintStates.Ambiguous)
            { LastOperatorRefusalReason = "Selected job is not Ambiguous."; return false; }
            if (local.PaperBytesWritten && !confirmDuplicateRisk)
            {
                LastOperatorRefusalReason =
                    "Paper bytes may have been written; explicit duplicate-risk confirmation is required.";
                _log("DurablePrint", "Return Ambiguous refused for job " + jobId +
                    ": paper bytes may have been written; explicit duplicate-risk confirmation required.");
                return false;
            }
            if (local.PaperBytesWritten)
                note = (note ?? string.Empty) +
                    " [DUPLICATE-RISK CONFIRMED: paper bytes YES, operator explicitly returned for reissue]";
            // Server contract: Returned is an explicit operator decision that
            // paper did not exit / may be reissued as a new print attempt.
            try
            {
                await _api.AckAsync(jobId, _queue.LeaseToken(local), "Returned",
                    "Operator returned ambiguous job: " + note, ct, local.Job.PrintAttemptId,
                    local.PaperBytesWritten)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogAckFailure(local, "Returned", ex);
                LastOperatorRefusalReason =
                    "Return to server failed; job remains Ambiguous and was not reissued. " +
                    "Check connection/server and retry Return. " + ex.Message;
                return false;
            }
            return _queue.RecordOperatorResolution(jobId,
                "ReturnedToServerBy:" + operatorName, note,
                LocalPrintStates.Superseded, DateTime.UtcNow, false);
            }
            finally { _queue.EndOperatorResolution(jobId); }
        }


        public async Task<bool> RetryAmbiguousNoPaperAsync(Guid jobId,
            string operatorName, string note, CancellationToken ct)
        {
            LastOperatorRefusalReason = null;
            if (!_queue.TryBeginOperatorResolution(jobId))
            {
                LastOperatorRefusalReason =
                    "Another operator action is already in progress for this job; wait and refresh.";
                return false;
            }
            try
            {
            var local = _queue.Get(jobId);
            if (local == null || local.State != LocalPrintStates.Ambiguous)
            { LastOperatorRefusalReason = "Selected job is not Ambiguous."; return false; }
            if (local.PaperBytesWritten)
            {
                LastOperatorRefusalReason =
                    "Paper bytes may have been written; retry-no-paper is refused. " +
                    "Check the printer, then Mark printed or Return with duplicate-risk confirmation.";
                return false;
            }
            if (!local.Job.PrintAttemptId.HasValue ||
                local.Job.PrintAttemptId.Value == Guid.Empty)
            {
                LastOperatorRefusalReason =
                    "This job has no printAttemptId (compatibility mode), so same-attempt " +
                    "retry-no-paper is not available. Use Return-to-server or Mark-printed.";
                return false;
            }
            // Compatibility-mode null-attempt Ambiguous has no attempt fence
            // for same-attempt retry; Return-to-server or Mark-printed only.
            // Operator asserts no paper exited and the durable marker agrees.
            // Renew fencing first; only then make the same attempt due again.
            // This does not depend on server Returned being implemented.
            try
            {
                var renewed = await _api.RenewLeaseAsync(jobId, _queue.LeaseToken(local),
                    local.Job.PrintAttemptId, ct).ConfigureAwait(false);
                if (renewed != null) _queue.UpdateLease(renewed);
            }
            catch (DurablePrintApiException ex) when (ex.IsConflict)
            {
                LastOperatorRefusalReason =
                    "Lease could not be renewed (conflict); job remains Ambiguous.";
                return false;
            }
            if (!_queue.RecordOperatorResolution(jobId,
                "RetryNoPaperBy:" + operatorName, note,
                LocalPrintStates.Claimed, DateTime.UtcNow, false))
            {
                LastOperatorRefusalReason =
                    "Job state changed before retry could be recorded; job remains Ambiguous.";
                return false;
            }
            LastOperatorRefusalReason = null;
            _log("DurablePrint", "Operator retry for Ambiguous no-paper job " + jobId);
            await ReconcileAsync(ct).ConfigureAwait(false);
            return true;
            }
            finally { _queue.EndOperatorResolution(jobId); }
        }

        private async Task ProcessSafelyAsync(LocalPrintJob local, CancellationToken ct)
        {
            try { await ProcessAsync(local, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (DurablePrintApiException ex) when (ex.IsUnauthorized) { throw; }
            catch (Exception ex)
            {
                // One poison job must not stop the branch. Paper-started jobs
                // are held Ambiguous; pre-paper jobs retry after a delay.
                _log("DurablePrint", "Job " + local.Job.Id + " isolated: " + ex.Message);
                var current = _queue.Get(local.Job.Id);
                if (current != null && current.State != LocalPrintStates.Ambiguous &&
                    current.State != LocalPrintStates.Superseded &&
                    current.State != LocalPrintStates.PrintedPendingAck &&
                    current.State != LocalPrintStates.PrintedAcked)
                    _queue.Transition(local.Job.Id,
                        current.PaperBytesWritten ? LocalPrintStates.Ambiguous : LocalPrintStates.Claimed,
                        DateTime.UtcNow, ex.Message,
                        current.PaperBytesWritten ? (DateTime?)null : DateTime.UtcNow.AddSeconds(30));
            }
        }

        private async Task ProcessAsync(LocalPrintJob local, CancellationToken ct)
        {
            var now = _serverClock.ServerNow(DateTime.UtcNow);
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

            try
            {
                await AckWithLatestLeaseAsync(local, "Received", null, ct, local.PaperBytesWritten).ConfigureAwait(false);
            }
            catch (DurablePrintApiException ex) when (ex.IsConflict)
            {
                LogAckFailure(local, "Received", ex);
                _queue.Transition(local.Job.Id, LocalPrintStates.Superseded, DateTime.UtcNow,
                    "Claim conflict; another agent owns the lease.");
                return;
            }
            catch (DurablePrintApiException ex) when (ex.IsUnauthorized) { throw; }
            catch (Exception ex)
            {
                LogAckFailure(local, "Received", ex);
                _queue.Transition(local.Job.Id, LocalPrintStates.Claimed, DateTime.UtcNow,
                    "Received ACK failed: " + ex.Message, DateTime.UtcNow.AddSeconds(30));
                return;
            }
            _queue.Transition(local.Job.Id, LocalPrintStates.Received, DateTime.UtcNow);

            DurableExecutionResult result;
            _queue.Transition(local.Job.Id, LocalPrintStates.Printing, DateTime.UtcNow);
            try { await AckWithLatestLeaseAsync(local, "Printing", null, ct, local.PaperBytesWritten).ConfigureAwait(false); }
            catch (DurablePrintApiException ex) when (ex.IsConflict)
            {
                LogAckFailure(local, "Printing", ex);
                _queue.Transition(local.Job.Id, LocalPrintStates.Superseded, DateTime.UtcNow,
                    "Lease lost before printing.");
                return;
            }
            catch (DurablePrintApiException ex) when (ex.IsUnauthorized) { throw; }
            catch (Exception ex)
            {
                LogAckFailure(local, "Printing", ex);
                // Do not write paper if the server did not accept Printing
                // for this lease/attempt.
                _queue.Transition(local.Job.Id, LocalPrintStates.Received, DateTime.UtcNow,
                    "Printing ACK failed: " + ex.Message, DateTime.UtcNow.AddSeconds(30));
                return;
            }

            var renewalConflict = new bool[1];
            DurableExecutionContext context = null;
            using (var executeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
            context = new DurableExecutionContext
            {
                CancellationToken = executeCts.Token,
                MarkPaperStarted = async () =>
                {
                    // Local point-of-no-return first (Flush(true)), then tell
                    // the server before the first printer byte. If fencing
                    // cannot be proved, throwing here prevents any byte.
                    _queue.MarkPaperStarted(local.Job.Id, DateTime.UtcNow);
                    local.PaperStarted = true;
                    local.PaperMarkerWritten = true;
                    local.PaperStartedAtUtc = DateTime.UtcNow;
                    try
                    {
                        if (_requirePaperStartedAck)
                            await AckWithLatestLeaseAsync(local, "PaperStarted", null,
                                executeCts.Token, true).ConfigureAwait(false);
                        // Require=false is a deliberate compatibility mode for
                        // a backend without PaperStarted: local marker still
                        // precedes bytes, but server has no mid-print signal.
                        _queue.MarkPaperWriteStarting(local.Job.Id, DateTime.UtcNow,
                            _requirePaperStartedAck);
                        local.PaperStartedAckAccepted = _requirePaperStartedAck;
                        local.PaperBytesWritten = true;
                    }
                    catch (DurablePrintApiException ex) when (ex.IsConflict)
                    {
                        context.PaperStartedAckConflict = true;
                        context.PaperStartedAckException = ex;
                        _queue.Transition(local.Job.Id, LocalPrintStates.Superseded,
                            DateTime.UtcNow, "PaperStarted ACK conflict; no byte was written.");
                        throw;
                    }
                    catch (Exception ex)
                    {
                        context.PaperStartedAckException = ex;
                        _queue.Transition(local.Job.Id, LocalPrintStates.Ambiguous,
                            DateTime.UtcNow,
                            "PaperStarted ACK not accepted; no byte was written, operator resolution required: " + ex.Message);
                        throw;
                    }
                }
            };
            var renewal = RenewLeaseLoopAsync(local, executeCts, renewalConflict);
            try { result = await _execute(local, context).ConfigureAwait(false); }
            catch (Exception ex)
            {
                result = local.PaperBytesWritten
                    ? DurableExecutionResult.Ambiguous(ex.Message)
                    : DurableExecutionResult.Failed(ex.Message);
            }
            finally
            {
                executeCts.Cancel();
                try { await renewal.ConfigureAwait(false); } catch { }
            }

            }
            if (context?.PaperStartedAckConflict == true) return;
            if (context?.PaperStartedAckException != null && !local.PaperBytesWritten)
            {
                // Marker-only: ACK failure wrote zero bytes and the job is
                // already Ambiguous (or Superseded on 409), so the audited
                // no-paper retry remains available after transient HTTP.
                if (context.PaperStartedAckException is DurablePrintApiException paperEx &&
                    paperEx.IsUnauthorized) throw paperEx;
                return;
            }
            if (renewalConflict[0] && result.Outcome == DurablePrintOutcome.Printed)
                result = DurableExecutionResult.Ambiguous(
                    "Lease renewal conflict during printing; operator reconciliation required.");
            if (result.Outcome == DurablePrintOutcome.Ambiguous || local.PaperBytesWritten &&
                result.Outcome == DurablePrintOutcome.Failed)
            {
                // Failed is reserved for "no byte was written". Once paper
                // may have started, a Failed ACK would make the server retry
                // and print page one again, so hold for operator resolution.
                _queue.Transition(local.Job.Id, LocalPrintStates.Ambiguous, DateTime.UtcNow,
                    result.Error ?? "Paper may have started; operator reconciliation required.");
                _log("DurablePrint", "Ambiguous after paper started for job " + local.Job.Id);
                return;
            }

            if (result.Outcome != DurablePrintOutcome.Printed)
            {
                try
                {
                    var failed = await AckWithLatestLeaseAsync(local, "Failed",
                        result.Error ?? "Printer failed", ct, false).ConfigureAwait(false);
                    var dead = string.Equals(failed?.Status, "DeadLetter", StringComparison.OrdinalIgnoreCase);
                    _queue.Transition(local.Job.Id,
                        dead ? LocalPrintStates.DeadLetter : LocalPrintStates.Failed,
                        DateTime.UtcNow, result.Error,
                        dead ? (DateTime?)null : DateTime.UtcNow.AddSeconds(30));
                }
                catch (Exception ex)
                {
                    LogAckFailure(local, "Failed", ex);
                    _queue.Transition(local.Job.Id, LocalPrintStates.Failed, DateTime.UtcNow,
                        "Failed ACK error: " + ex.Message, DateTime.UtcNow.AddSeconds(30));
                }
                return;
            }

            // Socket/spool acceptance is recorded before terminal Printed.
            try { await AckWithLatestLeaseAsync(local, "Spooled", null, ct, true).ConfigureAwait(false); }
            catch (Exception ex) { _log("DurablePrint", "Spooled ACK failed: " + ex.Message); }
            _queue.Transition(local.Job.Id, LocalPrintStates.PrintedPendingAck, DateTime.UtcNow,
                whatsAppPending: result.WhatsAppPending);
            local.State = LocalPrintStates.PrintedPendingAck;
            local.WhatsAppPending = result.WhatsAppPending;
            await AckPrintedAsync(local, ct).ConfigureAwait(false);
        }

        private void LogAckFailure(LocalPrintJob local, string stage, Exception ex)
        {
            var status = ex is DurablePrintApiException api
                ? " HTTP " + (int)api.StatusCode : string.Empty;
            _log("DurablePrint", "ACK failed: job=" + local.Job.Id +
                ", order=" + local.Job.OrderId + ", stage=" + stage + "," + status +
                " " + ex.Message);
        }

        private async Task<DurablePrintJob> AckWithLatestLeaseAsync(LocalPrintJob local,
            string stage, string error, CancellationToken ct, bool paperStarted)
        {
            var response = await _api.AckAsync(local.Job.Id, _queue.LeaseToken(local),
                stage, error, ct, local.Job.PrintAttemptId, paperStarted).ConfigureAwait(false);
            if (response?.PrintAttemptId.HasValue == true &&
                response.PrintAttemptId != local.Job.PrintAttemptId)
                _log("DurablePrint", "Contract violation: ACK response changed printAttemptId for job " +
                    local.Job.Id + "; keeping claimed attempt.");
            if (response != null && !string.IsNullOrEmpty(response.LeaseToken))
            {
                response.Id = local.Job.Id;
                _queue.UpdateLease(response);
                local.Job.LeaseExpiresAtUtc = response.LeaseExpiresAtUtc;
            }
            if (response?.ServerTimeUtc.HasValue == true)
                _serverClock.Update(response.ServerTimeUtc.Value, DateTime.UtcNow);
            return response;
        }

        private async Task RenewLeaseLoopAsync(LocalPrintJob local,
            CancellationTokenSource executeCts, bool[] renewalConflict)
        {
            var interval = _leaseRenewalInterval ?? TimeSpan.FromSeconds(30);
            if (local.Job.LeaseExpiresAtUtc.HasValue)
            {
                var remaining = local.Job.LeaseExpiresAtUtc.Value - _serverClock.ServerNow(DateTime.UtcNow);
                var suggested = TimeSpan.FromTicks(Math.Max(
                    TimeSpan.FromSeconds(5).Ticks, remaining.Ticks / 3));
                if (!_leaseRenewalInterval.HasValue && suggested < interval) interval = suggested;
            }
            while (!executeCts.IsCancellationRequested)
            {
                try { await Task.Delay(interval, executeCts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                try
                {
                    var renewed = await _api.RenewLeaseAsync(local.Job.Id,
                        _queue.LeaseToken(local), local.Job.PrintAttemptId,
                        executeCts.Token).ConfigureAwait(false);
                    if (renewed != null)
                    {
                        if (renewed.PrintAttemptId.HasValue &&
                            renewed.PrintAttemptId != local.Job.PrintAttemptId)
                            _log("DurablePrint", "Contract violation: renew changed printAttemptId for job " +
                                local.Job.Id + "; keeping claimed attempt.");
                        if (renewed.ServerTimeUtc.HasValue)
                            _serverClock.Update(renewed.ServerTimeUtc.Value, DateTime.UtcNow);
                        _queue.UpdateLease(renewed);
                        local.Job.LeaseExpiresAtUtc = renewed.LeaseExpiresAtUtc;
                    }
                }
                catch (DurablePrintApiException ex) when (ex.IsConflict)
                {
                    renewalConflict[0] = true;
                    _log("DurablePrint", "Lease renewal conflict for job " + local.Job.Id);
                    if (!local.PaperBytesWritten) executeCts.Cancel();
                    return;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    _log("DurablePrint", "Lease renewal failed: " + ex.Message);
                }
            }
        }

        private async Task AckPrintedAsync(LocalPrintJob local, CancellationToken ct)
        {
            try
            {
                await AckWithLatestLeaseAsync(local, "Printed", null, ct, true)
                    .ConfigureAwait(false);
            }
            catch (DurablePrintApiException ex) when (ex.IsConflict)
            {
                LogAckFailure(local, "Printed", ex);
                // Paper already exited but lease was reclaimed. Keep visible;
                // never reprint automatically.
                _queue.Transition(local.Job.Id, LocalPrintStates.Ambiguous, DateTime.UtcNow,
                    "Printed ACK conflict after printing; manual reconciliation required.");
                return;
            }
            catch (Exception ex)
            {
                LogAckFailure(local, "Printed", ex);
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
                local.WhatsAppIdempotencyKey =
                    _queue.EnsureWhatsAppIdempotencyKey(local.Job.Id, DateTime.UtcNow);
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
