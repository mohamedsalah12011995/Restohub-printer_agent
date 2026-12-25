using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PrintingAgent
{
    /// <summary>
    /// Crash-safe local queue. Every mutation is written to a temp file,
    /// flushed, then atomically replaced. A job is removed only after the
    /// backend Printed ACK (and any pending WhatsApp step) succeeds.
    /// Lease tokens are stored only through the supplied protector (DPAPI
    /// in the Windows agent).
    /// </summary>
    public class DurablePrintQueue
    {
        private readonly string _path;
        private readonly Func<string, string> _protect;
        private readonly Func<string, string> _unprotect;
        private readonly object _gate = new object();
        private readonly Action<string, string> _log;
        public int RecoveredAmbiguousCount { get; private set; }
        private List<LocalPrintJob> _jobs;
        private readonly HashSet<Guid> _operatorInFlight = new HashSet<Guid>();
        public bool AllowMissingPrintAttemptId { get; }
        public bool IsCorrupt { get; private set; }
        public string CorruptQuarantinePath { get; private set; }
        public string LoadError { get; private set; }

        public DurablePrintQueue(string path, Func<string, string> protect = null,
            Func<string, string> unprotect = null, Action<string, string> log = null,
            bool allowMissingPrintAttemptId = false)
        {
            AllowMissingPrintAttemptId = allowMissingPrintAttemptId;
            _log = log ?? ((a, b) => { });
            _path = path;
            _protect = protect ?? (v => v);
            _unprotect = unprotect ?? (v => v);
            _jobs = Load();
            RecoverAfterCrash();
        }

        public static string DefaultPath()
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(root, "RestoHub", "PrintingAgent", "durable-print-queue.json");
        }

        public IReadOnlyList<LocalPrintJob> Snapshot()
        {
            lock (_gate) return _jobs.Select(Clone).ToList();
        }

        public LocalPrintJob Get(Guid jobId)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Job.Id == jobId);
                return job == null ? null : Clone(job);
            }
        }

        /// <summary>Lightweight poll signal; no JSON clone of queue history.</summary>
        public List<Guid> AmbiguousJobIds()
        {
            lock (_gate) return _jobs
                .Where(j => j.State == LocalPrintStates.Ambiguous)
                .Select(j => j.Job.Id).ToList();
        }

        public bool TryBeginOperatorResolution(Guid jobId)
        {
            lock (_gate) return _operatorInFlight.Add(jobId);
        }

        public void EndOperatorResolution(Guid jobId)
        {
            lock (_gate) _operatorInFlight.Remove(jobId);
        }

        public bool UpsertClaimed(DurablePrintJob job, DateTime nowUtc) =>
            TryUpsertClaimed(job, nowUtc, out _);

        public bool TryUpsertClaimed(DurablePrintJob job, DateTime nowUtc,
            out string rejectionReason)
        {
            rejectionReason = null;
            if (IsCorrupt) { rejectionReason = "local-queue-corrupt"; return false; }
            if (job == null || job.Id == Guid.Empty)
            { rejectionReason = "invalid-job-id"; return false; }
            if (AllowMissingPrintAttemptId &&
                job.PrintAttemptId.HasValue && job.PrintAttemptId.Value == Guid.Empty)
                job.PrintAttemptId = null; // Guid.Empty means absent in compat
            if (!AllowMissingPrintAttemptId &&
                (!job.PrintAttemptId.HasValue || job.PrintAttemptId.Value == Guid.Empty))
            {
                // Strict mode: printAttemptId is mandatory; N1 reset depends
                // on it. Compatibility mode explicitly allows a legacy
                // backend to omit it, with the documented weaker fencing.
                rejectionReason = "missing-print-attempt-id";
                return false;
            }
            lock (_gate)
            {
                var existing = Find(job);
                if (existing != null)
                {
                    var attemptChanged = existing.Job.PrintAttemptId != job.PrintAttemptId;
                    // Duplicate wake-up/claim for a job already printed locally
                    // must never make it printable again.
                    if (existing.State == LocalPrintStates.PrintedPendingAck ||
                        existing.State == LocalPrintStates.PrintedAcked)
                    { rejectionReason = "already-printed-locally"; return false; }
                    if (existing.State == LocalPrintStates.Ambiguous && !attemptChanged)
                    {
                        // Refresh the saved lease for operator resolution, but
                        // never make the same ambiguous attempt printable again.
                        existing.Job = job;
                        existing.ProtectedLeaseToken = Protect(job.LeaseToken);
                        existing.UpdatedAtUtc = nowUtc;
                        Save();
                        rejectionReason = "ambiguous-same-attempt";
                        return false;
                    }
                    var resetAttemptProgress = attemptChanged ||
                        existing.State == LocalPrintStates.Superseded ||
                        existing.State == LocalPrintStates.Failed ||
                        existing.State == LocalPrintStates.DeadLetter;
                    existing.Job = job;
                    existing.ProtectedLeaseToken = Protect(job.LeaseToken);
                    existing.State = LocalPrintStates.Claimed;
                    existing.NextAttemptAtUtc = null;
                    existing.UpdatedAtUtc = nowUtc;
                    if (resetAttemptProgress)
                    {
                        // Paper/progress markers belong to one print attempt.
                        // A reissue must not inherit PaperStarted (N1) or
                        // completed-record progress from the prior attempt.
                        existing.PaperStarted = false;
                        existing.PaperMarkerWritten = false;
                        existing.PaperStartedAckAccepted = false;
                        existing.PaperBytesWritten = false;
                        existing.PaperStartedAtUtc = null;
                        existing.CompletedRecordKeys = new System.Collections.Generic.List<string>();
                        existing.WhatsAppPending = false;
                        existing.WhatsAppSent = false;
                        existing.WhatsAppIdempotencyKey = null;
                        existing.LastError = null;
                    }
                }
                else
                {
                    _jobs.Add(new LocalPrintJob
                    {
                        Job = job,
                        State = LocalPrintStates.Claimed,
                        ProtectedLeaseToken = Protect(job.LeaseToken),
                        UpdatedAtUtc = nowUtc
                    });
                }
                Save();
                return true;
            }
        }

        public List<LocalPrintJob> Due(DateTime nowUtc)
        {
            if (IsCorrupt) return new List<LocalPrintJob>();
            lock (_gate)
            {
                return _jobs
                    .Where(j => IsDue(j, nowUtc))
                    .OrderByDescending(j => j.Job.Priority)
                    .ThenBy(j => j.Job.DepartmentId ?? int.MaxValue)
                    .ThenBy(j => j.Job.PrinterId ?? int.MaxValue)
                    .ThenBy(j => j.Job.CreatedAtUtc)
                    .Select(Clone).ToList();
            }
        }

        public bool RestoreBackup()
        {
            lock (_gate)
            {
                if (!IsCorrupt) return false;
                var backup = _path + ".bak";
                if (!File.Exists(backup)) return false;
                try
                {
                    var jobs = Parse(File.ReadAllText(backup));
                    _jobs = jobs;
                    IsCorrupt = false;
                    LoadError = null;
                    RecoverAfterCrash();
                    Save();
                    return true;
                }
                catch { return false; }
            }
        }

        public bool AcknowledgeCorruptQueue(string operatorName, string note, DateTime nowUtc)
        {
            lock (_gate)
            {
                if (!IsCorrupt) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                var auditPath = _path + ".corrupt-ack-" + nowUtc.ToString("yyyyMMddHHmmss") + ".json";
                File.WriteAllText(auditPath, JsonConvert.SerializeObject(new
                {
                    acknowledgedAtUtc = nowUtc,
                    operatorName,
                    note,
                    quarantinePath = CorruptQuarantinePath,
                    loadError = LoadError
                }, Formatting.Indented));
                _jobs = new List<LocalPrintJob>();
                IsCorrupt = false;
                LoadError = null;
                Save();
                return true;
            }
        }

        public bool RecordOperatorResolution(Guid jobId, string resolution, string note,
            string state, DateTime nowUtc, bool? whatsAppPending = null)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Job.Id == jobId);
                // Operator actions are valid only from Ambiguous. An
                // unconditional write here could resurrect PrintedAcked as
                // Claimed and make poll print the receipt a second time.
                if (job == null || job.State != LocalPrintStates.Ambiguous) return false;
                job.OperatorResolution = resolution;
                job.OperatorNote = note;
                job.OperatorResolvedAtUtc = nowUtc;
                job.State = state;
                job.UpdatedAtUtc = nowUtc;
                job.LastError = note;
                if (whatsAppPending.HasValue) job.WhatsAppPending = whatsAppPending.Value;
                Save();
                return true;
            }
        }

        public void UpdateLease(DurablePrintJob renewed)
        {
            if (renewed == null || renewed.Id == Guid.Empty) return;
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Job.Id == renewed.Id);
                if (job == null) return;
                job.Job.LeaseExpiresAtUtc = renewed.LeaseExpiresAtUtc;
                if (!string.IsNullOrEmpty(renewed.LeaseToken))
                {
                    job.ProtectedLeaseToken = Protect(renewed.LeaseToken);
                    job.Job.LeaseToken = renewed.LeaseToken;
                }
                job.UpdatedAtUtc = DateTime.UtcNow;
                Save();
            }
        }

        public string LeaseToken(LocalPrintJob job)
        {
            if (job?.Job == null) return null;
            // Always read the queue's current protected token. A coordinator
            // clone captured at claim time is stale if renew rotates it.
            lock (_gate)
            {
                var current = _jobs.FirstOrDefault(j => j.Job.Id == job.Job.Id);
                var protectedToken = current?.ProtectedLeaseToken ?? job.ProtectedLeaseToken;
                if (string.IsNullOrEmpty(protectedToken)) return null;
                try { return _unprotect(protectedToken); } catch { return null; }
            }
        }

        public void Transition(Guid jobId, string state, DateTime nowUtc,
            string error = null, DateTime? nextAttemptAtUtc = null, bool? whatsAppPending = null)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Job.Id == jobId);
                if (job == null) return;
                job.State = state;
                job.UpdatedAtUtc = nowUtc;
                job.LastError = error;
                job.NextAttemptAtUtc = nextAttemptAtUtc;
                if (whatsAppPending.HasValue) job.WhatsAppPending = whatsAppPending.Value;
                Save();
            }
        }

        /// <summary>
        /// Persist the point of no return. This must complete (including
        /// Flush(true) in Save) before the first byte is written to a printer.
        /// </summary>
        public void MarkPaperStarted(Guid jobId, DateTime nowUtc)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Job.Id == jobId);
                if (job == null) throw new InvalidOperationException("Print job is not in the local queue.");
                if (!job.PaperStarted)
                {
                    job.PaperStarted = true;
                    job.PaperStartedAtUtc = nowUtc;
                }
                job.PaperMarkerWritten = true;
                job.State = LocalPrintStates.Printing;
                job.UpdatedAtUtc = nowUtc;
                Save();
            }
        }

        /// <summary>
        /// Persist ACK acceptance and the point where the writer is about
        /// to emit the first byte. This is deliberately separate from the
        /// pre-ACK marker: marker-only means zero bytes were written.
        /// </summary>
        public void MarkPaperWriteStarting(Guid jobId, DateTime nowUtc,
            bool ackAccepted)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Job.Id == jobId);
                if (job == null) throw new InvalidOperationException("Print job is not in the local queue.");
                if (ackAccepted) job.PaperStartedAckAccepted = true;
                job.PaperBytesWritten = true;
                job.State = LocalPrintStates.Printing;
                job.UpdatedAtUtc = nowUtc;
                Save();
            }
        }

        public string EnsureWhatsAppIdempotencyKey(Guid jobId, DateTime nowUtc,
            string recipient = null)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Job.Id == jobId);
                if (job == null) return null;
                var recipientScope = string.IsNullOrWhiteSpace(recipient)
                    ? null : RecipientScope(recipient);
                var desired = "restohub-whatsapp:" + job.Job.Id + ":" +
                    (job.Job.PrintAttemptId?.ToString() ?? "null-attempt") +
                    (recipientScope == null ? string.Empty : ":" + recipientScope);
                // A recipient-scoped key replaces the generic pre-send key
                // before Main sends; thereafter it is stable across restart.
                if (string.IsNullOrEmpty(job.WhatsAppIdempotencyKey) ||
                    (recipientScope != null && job.WhatsAppIdempotencyKey != desired))
                {
                    job.WhatsAppIdempotencyKey = desired;
                    job.UpdatedAtUtc = nowUtc;
                    Save(); // persisted before any WhatsApp send attempt
                }
                return job.WhatsAppIdempotencyKey;
            }
        }

        private static string RecipientScope(string recipient)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                    recipient.Trim()));
                return "recipient-" + BitConverter.ToString(hash, 0, 8)
                    .Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        public void MarkWhatsAppSent(Guid jobId, DateTime nowUtc)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Job.Id == jobId);
                if (job == null) return;
                job.WhatsAppSent = true;
                job.WhatsAppPending = false;
                job.UpdatedAtUtc = nowUtc;
                Save();
            }
        }

        public bool IsRecordCompleted(Guid jobId, string recordKey)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Job.Id == jobId);
                return job != null && job.CompletedRecordKeys != null &&
                       job.CompletedRecordKeys.Contains(recordKey);
            }
        }

        public void MarkRecordCompleted(Guid jobId, string recordKey, DateTime nowUtc)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Job.Id == jobId);
                if (job == null) return;
                if (job.CompletedRecordKeys == null) job.CompletedRecordKeys = new List<string>();
                if (!job.CompletedRecordKeys.Contains(recordKey)) job.CompletedRecordKeys.Add(recordKey);
                job.UpdatedAtUtc = nowUtc;
                Save();
            }
        }

        /// <summary>
        /// Bounded local history. Unresolved Ambiguous is never pruned;
        /// DeadLetter is retained longer for audit. Failed/Superseded mean
        /// no local bytes are awaiting resolution and may be reclaimed by
        /// the server as a fresh claim if still relevant.
        /// </summary>
        public int PruneTerminal(DateTime nowUtc,
            TimeSpan? terminalRetention = null, TimeSpan? deadLetterRetention = null)
        {
            if (IsCorrupt) return 0;
            var terminal = terminalRetention ?? TimeSpan.FromDays(7);
            var dead = deadLetterRetention ?? TimeSpan.FromDays(30);
            lock (_gate)
            {
                var removed = _jobs.RemoveAll(job =>
                    (job.State == LocalPrintStates.DeadLetter &&
                        nowUtc - job.UpdatedAtUtc >= dead) ||
                    ((job.State == LocalPrintStates.Failed ||
                      job.State == LocalPrintStates.Superseded ||
                      (job.State == LocalPrintStates.PrintedAcked && !job.WhatsAppPending)) &&
                        nowUtc - job.UpdatedAtUtc >= terminal));
                if (removed > 0) Save();
                return removed;
            }
        }

        public bool RemoveCompleted(Guid jobId)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Job.Id == jobId);
                if (job == null) return false;
                if (job.State != LocalPrintStates.PrintedAcked || job.WhatsAppPending)
                    return false;
                _jobs.Remove(job);
                Save();
                return true;
            }
        }

        private static bool IsDue(LocalPrintJob job, DateTime nowUtc)
        {
            // ACK/WhatsApp recovery is driven by reconcile/poll cadence and
            // must not be hidden by a stale local next-attempt timestamp.
            if (job.State != LocalPrintStates.PrintedPendingAck &&
                job.State != LocalPrintStates.PrintedAcked &&
                job.NextAttemptAtUtc.HasValue && job.NextAttemptAtUtc.Value > nowUtc)
                return false;
            return job.State == LocalPrintStates.Claimed ||
                   job.State == LocalPrintStates.Received ||
                   job.State == LocalPrintStates.PrintedPendingAck ||
                   job.State == LocalPrintStates.PrintedAcked;
        }

        private LocalPrintJob Find(DurablePrintJob job)
        {
            return _jobs.FirstOrDefault(j => j.Job.Id == job.Id ||
                (!string.IsNullOrEmpty(job.IdempotencyKey) &&
                 string.Equals(j.Job.IdempotencyKey, job.IdempotencyKey, StringComparison.Ordinal)));
        }

        private void RecoverAfterCrash()
        {
            var changed = false;
            foreach (var job in _jobs)
            {
                // Paper may or may not have exited. Never auto-reprint an
                // ambiguous in-flight job; it stays visible for reconciliation.
                var terminal = job.State == LocalPrintStates.Superseded ||
                    job.State == LocalPrintStates.Failed ||
                    job.State == LocalPrintStates.DeadLetter ||
                    job.State == LocalPrintStates.PrintedPendingAck ||
                    job.State == LocalPrintStates.PrintedAcked;
                if (!terminal && (job.PaperBytesWritten ||
                    job.State == LocalPrintStates.Printing ||
                    job.State == LocalPrintStates.Spooled))
                {
                    job.State = LocalPrintStates.Ambiguous;
                    job.LastError = "Recovered after restart during printing; manual reconciliation required.";
                    RecoveredAmbiguousCount++;
                    _log("DurableQueue", "Ambiguous job recovered after restart: order " +
                        job.Job.OrderId + ", markerWritten=" + job.PaperMarkerWritten +
                        ", bytesWritten=" + job.PaperBytesWritten +
                        "; operator decision required.");
                    changed = true;
                }
            }
            if (changed) Save();
        }

        private string Protect(string value) =>
            string.IsNullOrEmpty(value) ? null : _protect(value);

        private List<LocalPrintJob> Load()
        {
            if (!File.Exists(_path)) return new List<LocalPrintJob>();
            try
            {
                return Parse(File.ReadAllText(_path));
            }
            catch (Exception ex)
            {
                // Fail closed: this file is the only local memory that paper
                // may already have exited. Quarantine it and block claim /
                // printing until an operator restores or acknowledges it.
                IsCorrupt = true;
                LoadError = ex.Message;
                try
                {
                    CorruptQuarantinePath = _path + ".corrupt-" +
                        DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
                    File.Move(_path, CorruptQuarantinePath);
                }
                catch
                {
                    try
                    {
                        CorruptQuarantinePath = _path + ".corrupt-" +
                            DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
                        File.Copy(_path, CorruptQuarantinePath, true);
                    }
                    catch { CorruptQuarantinePath = _path; }
                }
                return new List<LocalPrintJob>();
            }
        }

        private static List<LocalPrintJob> Parse(string json)
        {
            var jobs = JsonConvert.DeserializeObject<List<LocalPrintJob>>(json);
            if (jobs == null || jobs.Any(j => j == null || j.Job == null || j.Job.Id == Guid.Empty))
                throw new InvalidDataException("Durable print queue contains an invalid job record.");
            foreach (var job in jobs)
            {
                // Pre-3.1 records have only PaperStarted. Treat that legacy
                // marker conservatively as bytes-may-have-been-written.
                if (job.PaperStarted && !job.PaperMarkerWritten &&
                    !job.PaperStartedAckAccepted && !job.PaperBytesWritten)
                {
                    job.PaperMarkerWritten = true;
                    job.PaperBytesWritten = true;
                }
                if (job.CompletedRecordKeys == null)
                    job.CompletedRecordKeys = new List<string>();
            }
            return jobs;
        }

        private void Save()
        {
            if (IsCorrupt)
                throw new InvalidOperationException(
                    "Local print queue is corrupt and quarantined; operator recovery is required.");
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            var temp = _path + ".tmp";
            var json = JsonConvert.SerializeObject(_jobs, Formatting.Indented);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(true);
            }
            if (File.Exists(_path)) File.Replace(temp, _path, null);
            else File.Move(temp, _path);
            try { File.Copy(_path, _path + ".bak", true); } catch { }
        }

        private static LocalPrintJob Clone(LocalPrintJob job) =>
            JsonConvert.DeserializeObject<LocalPrintJob>(JsonConvert.SerializeObject(job));
    }
}
