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
        private List<LocalPrintJob> _jobs;

        public DurablePrintQueue(string path, Func<string, string> protect = null,
            Func<string, string> unprotect = null)
        {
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

        public bool UpsertClaimed(DurablePrintJob job, DateTime nowUtc)
        {
            if (job == null || job.Id == Guid.Empty) return false;
            lock (_gate)
            {
                var existing = Find(job);
                if (existing != null)
                {
                    // Duplicate wake-up/claim for a job already printed locally
                    // must never make it printable again.
                    if (existing.State == LocalPrintStates.Ambiguous)
                    {
                        // Refresh the saved lease for operator resolution, but
                        // never make an ambiguous paper attempt printable again.
                        existing.Job = job;
                        existing.ProtectedLeaseToken = Protect(job.LeaseToken);
                        existing.UpdatedAtUtc = nowUtc;
                        Save();
                        return false;
                    }
                    if (existing.State == LocalPrintStates.PrintedPendingAck ||
                        existing.State == LocalPrintStates.PrintedAcked)
                        return false;
                    existing.Job = job;
                    existing.ProtectedLeaseToken = Protect(job.LeaseToken);
                    existing.State = LocalPrintStates.Claimed;
                    existing.NextAttemptAtUtc = null;
                    existing.UpdatedAtUtc = nowUtc;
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

        public string LeaseToken(LocalPrintJob job)
        {
            if (job == null || string.IsNullOrEmpty(job.ProtectedLeaseToken)) return null;
            try { return _unprotect(job.ProtectedLeaseToken); } catch { return null; }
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
                job.State = LocalPrintStates.Printing;
                job.UpdatedAtUtc = nowUtc;
                Save();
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
                if (job.PaperStarted && job.State != LocalPrintStates.PrintedPendingAck &&
                    job.State != LocalPrintStates.PrintedAcked ||
                    job.State == LocalPrintStates.Printing || job.State == LocalPrintStates.Spooled)
                {
                    job.State = LocalPrintStates.Ambiguous;
                    job.LastError = "Recovered after restart during printing; manual reconciliation required.";
                    changed = true;
                }
            }
            if (changed) Save();
        }

        private string Protect(string value) =>
            string.IsNullOrEmpty(value) ? null : _protect(value);

        private List<LocalPrintJob> Load()
        {
            try
            {
                if (!File.Exists(_path)) return new List<LocalPrintJob>();
                var jobs = JsonConvert.DeserializeObject<List<LocalPrintJob>>(File.ReadAllText(_path));
                return jobs ?? new List<LocalPrintJob>();
            }
            catch
            {
                // Preserve a corrupt queue for inspection instead of silently
                // discarding potentially unprinted jobs.
                try
                {
                    if (File.Exists(_path))
                        File.Copy(_path, _path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"), true);
                }
                catch { }
                return new List<LocalPrintJob>();
            }
        }

        private void Save()
        {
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
        }

        private static LocalPrintJob Clone(LocalPrintJob job) =>
            JsonConvert.DeserializeObject<LocalPrintJob>(JsonConvert.SerializeObject(job));
    }
}
