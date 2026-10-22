using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using PrintingAgent.Models;

namespace PrintingAgent.Printing
{
    /// <summary>
    /// File-backed store for accepted print jobs.
    ///
    /// Each order is stored as one JSON document in the queue directory. Writes are
    /// performed through a temporary file so a process crash cannot leave a partially
    /// written queue document. All state transitions are persisted before the next
    /// action is taken, which is what makes recovery after an agent restart possible.
    /// </summary>
    public sealed class PrintJobStore
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            DateTimeZoneHandling = DateTimeZoneHandling.Utc,
            NullValueHandling = NullValueHandling.Ignore,
            ObjectCreationHandling = ObjectCreationHandling.Replace
        };

        private readonly object _gate = new object();
        private readonly Dictionary<string, PersistedPrintJob> _jobs =
            new Dictionary<string, PersistedPrintJob>(StringComparer.OrdinalIgnoreCase);

        private readonly string _directory;
        private readonly string _corruptDirectory;
        private readonly int _maxPrintAttempts;
        private readonly int _maxSyncAttempts;
        private readonly Action<string> _log;

        public PrintJobStore(
            string directory,
            int maxPrintAttempts = 5,
            int maxSyncAttempts = 20,
            Action<string> log = null)
        {
            if (string.IsNullOrWhiteSpace(directory))
                throw new ArgumentException("A queue directory is required.", nameof(directory));

            _directory = Path.GetFullPath(directory);
            _corruptDirectory = Path.Combine(_directory, "corrupt");
            _maxPrintAttempts = maxPrintAttempts > 0 ? maxPrintAttempts : 5;
            _maxSyncAttempts = maxSyncAttempts > 0 ? maxSyncAttempts : 20;
            _log = log;

            Directory.CreateDirectory(_directory);
            VerifyAtomicReplace(_directory, _log);
            Load();
        }

        public string DirectoryPath => _directory;

        public IReadOnlyList<PersistedPrintJob> GetAll()
        {
            lock (_gate)
            {
                return _jobs.Values.ToList();
            }
        }

        /// <summary>
        /// Persists a complete order payload. Returns null when any job for the same
        /// order already exists, which prevents duplicate printing if the backend or
        /// SignalR delivers the same order notification twice. Failed or ambiguous
        /// documents must be retried explicitly through <see cref="RetryFailedDocument"/>.
        /// </summary>
        public PersistedPrintJob Accept(
            int orderId,
            IList<PrintRecord> records,
            byte[] logoBytes,
            string agentCode,
            DateTime nowUtc)
        {
            ValidateRecords(records);

            lock (_gate)
            {
                var existing = FindJobForOrder(orderId);
                if (existing != null)
                {
                    _log?.Invoke($"Order #{orderId} already has queue document '{existing.JobId}'; automatic duplicate notification ignored. Use the local Log window to retry failed documents.");
                    return null;
                }

                var persisted = new PersistedPrintJob
                {
                    JobId = Guid.NewGuid().ToString("N"),
                    OrderId = orderId,
                    AgentCode = agentCode,
                    AcceptedAtUtc = nowUtc,
                    LogoBase64 = logoBytes == null || logoBytes.Length == 0
                        ? null
                        : Convert.ToBase64String(logoBytes),
                    Records = new List<PersistedPrintRecord>()
                };

                for (var i = 0; i < records.Count; i++)
                {
                    persisted.Records.Add(new PersistedPrintRecord
                    {
                        RecordId = BuildRecordId(records[i], i),
                        DocumentKey = BuildDocumentKey(records[i]),
                        Job = records[i],
                        State = PrintRecordState.Pending,
                        NextPrintAttemptAtUtc = nowUtc
                    });
                }

                try
                {
                    Save(persisted);
                }
                catch
                {
                    // File.Replace/File.Move is the last operation in Save. If the
                    // document is already on disk, the write succeeded even though the
                    // call reported an error; accepting it avoids a second queue
                    // document for the same order after a retry.
                    if (File.Exists(GetFilePath(persisted)))
                    {
                        _jobs[persisted.JobId] = persisted;
                        return persisted;
                    }

                    throw;
                }

                _jobs[persisted.JobId] = persisted;
                return persisted;
            }
        }

        /// <summary>
        /// Reuses the persisted payload for an explicitly retried failed/ambiguous
        /// document. No backend fetch is required, so a partial retry still works when
        /// the backend has already marked those items printed or the agent is offline.
        /// Documents already printed are never reset.
        /// </summary>
        public bool RetryFailedDocument(int orderId, string documentKey, DateTime nowUtc)
        {
            lock (_gate)
            {
                var job = FindJobForOrder(orderId);
                if (job == null)
                {
                    _log?.Invoke($"Order #{orderId} has no queue document to retry.");
                    return false;
                }

                var retryable = job.Records
                    .Where(record => record != null &&
                        (record.State == PrintRecordState.Failed || record.State == PrintRecordState.Ambiguous) &&
                        (string.IsNullOrWhiteSpace(documentKey) ||
                         string.Equals(record.DocumentKey, documentKey, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                if (!string.IsNullOrWhiteSpace(documentKey) && retryable.Count == 0)
                {
                    var alreadyPrinted = job.Records.Any(record =>
                        record.State == PrintRecordState.Printed &&
                        string.Equals(record.DocumentKey, documentKey, StringComparison.OrdinalIgnoreCase));

                    _log?.Invoke(alreadyPrinted
                        ? $"Order #{orderId}: requested document is already printed and will not be reprinted."
                        : $"Order #{orderId}: requested document has no failed or ambiguous record to retry.");
                    return false;
                }

                if (retryable.Count == 0)
                {
                    _log?.Invoke($"Order #{orderId} has no failed or ambiguous document to retry.");
                    return false;
                }

                foreach (var record in retryable)
                {
                    record.State = PrintRecordState.Pending;
                    record.PrintAttempts = 0;
                    record.NextPrintAttemptAtUtc = nowUtc;
                    record.PrintedAtUtc = null;
                    record.LastPrintError = null;
                    record.AmbiguityReported = false;
                    record.FailureReported = false;
                    record.ManuallyResolvedAsPrinted = false;
                    record.StatusSynced = false;
                    record.SyncAttempts = 0;
                    record.SyncAbandoned = false;
                    record.NextSyncAttemptAtUtc = null;
                    record.LastSyncError = null;
                    record.NotificationAttempted = false;
                    _log?.Invoke($"Order #{job.OrderId} on {DescribePrinter(record)} was queued for explicit retry from its persisted payload.");
                }

                Save(job);
                return true;
            }
        }

        private void ValidateRecords(IList<PrintRecord> records)
        {
            if (records == null || records.Count == 0)
                throw new ArgumentException("At least one print record is required.", nameof(records));

            for (var i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (record == null || record.PrintData == null || record.Printer == null)
                    throw new ArgumentException("Every print record must contain order data and a printer.", nameof(records));
            }
        }

        private PersistedPrintJob FindJobForOrder(int orderId)
        {
            return _jobs.Values
                .Where(job => job.OrderId == orderId)
                .OrderByDescending(job => job.AcceptedAtUtc)
                .FirstOrDefault();
        }

        public IReadOnlyList<DuePrintRecord> GetDuePrintRecords(DateTime nowUtc)
        {
            lock (_gate)
            {
                return _jobs.Values
                    .Where(job => job.Records != null)
                    .SelectMany(job => job.Records
                        .Where(record => record != null
                            && record.State == PrintRecordState.Pending
                            && (!record.NextPrintAttemptAtUtc.HasValue || record.NextPrintAttemptAtUtc.Value <= nowUtc))
                        .Select(record => new DuePrintRecord(job, record)))
                    .OrderBy(due => due.Job.AcceptedAtUtc)
                    .ToList();
            }
        }

        public IReadOnlyList<DuePrintRecord> GetDueSyncRecords(DateTime nowUtc)
        {
            lock (_gate)
            {
                return _jobs.Values
                    .Where(job => job.Records != null)
                    .SelectMany(job => job.Records
                        .Where(record => record != null
                            && record.State == PrintRecordState.Printed
                            && !record.StatusSynced
                            && (!record.NextSyncAttemptAtUtc.HasValue || record.NextSyncAttemptAtUtc.Value <= nowUtc))
                        .Select(record => new DuePrintRecord(job, record)))
                    // A repeatedly failing older record must not starve a later record.
                    // The failed record's next attempt moves forward, so a healthy record
                    // whose attempt time is still in the past is selected first next pass.
                    .OrderBy(due => due.Record.NextSyncAttemptAtUtc)
                    .ThenBy(due => due.Record.PrintedAtUtc)
                    .ThenBy(due => due.Record.RecordId, StringComparer.Ordinal)
                    .ToList();
            }
        }

        public IReadOnlyList<DuePrintRecord> GetPendingNotifications()
        {
            lock (_gate)
            {
                return _jobs.Values
                    .Where(job => job.Records != null)
                    .SelectMany(job => job.Records
                        .Where(record => record != null
                            && record.State == PrintRecordState.Printed
                            && !record.NotificationAttempted)
                        .Select(record => new DuePrintRecord(job, record)))
                    .OrderBy(due => due.Record.PrintedAtUtc)
                    .ThenBy(due => due.Record.RecordId, StringComparer.Ordinal)
                    .ToList();
            }
        }

        /// <summary>
        /// Marks the record as actively printing and increments its attempt counter.
        /// The record is persisted as Printing before any bytes are sent. A process
        /// crash leaves it in Printing; recovery converts that to Ambiguous and never
        /// retries it automatically.
        /// </summary>
        public void MarkPrinting(string jobId, string recordId, DateTime nowUtc)
        {
            lock (_gate)
            {
                Find(jobId, recordId, out var job, out var record);
                RequireState(record, PrintRecordState.Pending, "start printing");

                // Keep the in-memory state aligned with the last durable state if the
                // transition cannot be written. No bytes have been sent at this point,
                // so the record can safely be attempted again on the next pass.
                var previousState = record.State;
                var previousAttempts = record.PrintAttempts;
                var previousNextAttempt = record.NextPrintAttemptAtUtc;
                var previousError = record.LastPrintError;

                record.State = PrintRecordState.Printing;
                record.PrintAttempts++;
                record.NextPrintAttemptAtUtc = null;
                record.LastPrintError = null;

                try
                {
                    Save(job);
                }
                catch
                {
                    record.State = previousState;
                    record.PrintAttempts = previousAttempts;
                    record.NextPrintAttemptAtUtc = previousNextAttempt;
                    record.LastPrintError = previousError;
                    throw;
                }
            }
        }

        public void MarkPrinted(string jobId, string recordId, DateTime nowUtc)
        {
            lock (_gate)
            {
                Find(jobId, recordId, out var job, out var record);
                RequireState(record, PrintRecordState.Printing, "finish printing");
                record.State = PrintRecordState.Printed;
                record.PrintedAtUtc = nowUtc;
                record.NextPrintAttemptAtUtc = null;
                record.StatusSynced = false;
                record.SyncAbandoned = false;
                record.SyncAttempts = 0;
                record.NextSyncAttemptAtUtc = nowUtc;
                record.LastSyncError = null;
                record.NotificationAttempted = false;
                record.AmbiguityReported = true;
                record.ManuallyResolvedAsPrinted = false;
                record.LastPrintError = null;
                Save(job);
            }
        }

        public void MarkPrintFailed(string jobId, string recordId, string error, DateTime nowUtc)
        {
            lock (_gate)
            {
                Find(jobId, recordId, out var job, out var record);
                RequireState(record, PrintRecordState.Printing, "record a print failure");
                record.LastPrintError = error;

                if (record.PrintAttempts >= _maxPrintAttempts)
                {
                    record.State = PrintRecordState.Failed;
                    record.NextPrintAttemptAtUtc = null;
                    record.FailureReported = false;
                    _log?.Invoke($"Order #{job.OrderId} on {DescribePrinter(record)} failed after {record.PrintAttempts} attempt(s): {error}");
                }
                else
                {
                    record.State = PrintRecordState.Pending;
                    record.NextPrintAttemptAtUtc = nowUtc.Add(PrintRetryPolicy.GetPrintDelay(record.PrintAttempts));
                }

                Save(job);
            }
        }

        /// <summary>
        /// Records an indeterminate physical outcome. This is deliberately not a
        /// retryable failure: the document may already have printed.
        /// </summary>
        public void MarkPrintAmbiguous(string jobId, string recordId, string error, DateTime nowUtc)
        {
            lock (_gate)
            {
                Find(jobId, recordId, out var job, out var record);
                if (record.State != PrintRecordState.Printing && record.State != PrintRecordState.Printed)
                {
                    throw new InvalidOperationException(
                        $"Cannot record an ambiguous print outcome for record '{record.RecordId}': actual state {record.State}.");
                }
                record.State = PrintRecordState.Ambiguous;
                record.PrintedAtUtc = null;
                record.NextPrintAttemptAtUtc = null;
                record.LastPrintError = error;
                record.AmbiguityReported = false;
                record.ManuallyResolvedAsPrinted = false;
                record.StatusSynced = false;
                record.SyncAttempts = 0;
                record.SyncAbandoned = false;
                record.NextSyncAttemptAtUtc = null;
                record.LastSyncError = null;
                record.NotificationAttempted = false;
                Save(job);
            }
        }

        public void MarkAmbiguityReported(string jobId, string recordId)
        {
            lock (_gate)
            {
                Find(jobId, recordId, out var job, out var record);

                // An operator can retry or resolve an ambiguous record while the
                // coordinator is reporting it. Do not mutate a record that has already
                // moved to another state.
                if (record.State != PrintRecordState.Ambiguous || record.AmbiguityReported)
                    return;

                record.AmbiguityReported = true;
                Save(job);
            }
        }

        public IReadOnlyList<DuePrintRecord> GetUnreportedAmbiguous()
        {
            lock (_gate)
            {
                return _jobs.Values
                    .Where(job => job.Records != null)
                    .SelectMany(job => job.Records
                        .Where(record => record != null
                            && record.State == PrintRecordState.Ambiguous
                            && !record.AmbiguityReported)
                        .Select(record => new DuePrintRecord(job, record)))
                    .OrderBy(due => due.Job.AcceptedAtUtc)
                    .ToList();
            }
        }

        /// <summary>
        /// Final failures are persisted but the Log list is in-memory. Re-surface
        /// unreported failures at startup so a retained failed document remains
        /// manually retryable after an agent restart.
        /// </summary>
        public void MarkFailureReported(string jobId, string recordId)
        {
            lock (_gate)
            {
                Find(jobId, recordId, out var job, out var record);

                if (record.State != PrintRecordState.Failed || record.FailureReported)
                    return;

                record.FailureReported = true;
                Save(job);
            }
        }

        public IReadOnlyList<DuePrintRecord> GetUnreportedFailures()
        {
            lock (_gate)
            {
                return _jobs.Values
                    .Where(job => job.Records != null)
                    .SelectMany(job => job.Records
                        .Where(record => record != null
                            && record.State == PrintRecordState.Failed
                            && !record.FailureReported)
                        .Select(record => new DuePrintRecord(job, record)))
                    .OrderBy(due => due.Job.AcceptedAtUtc)
                    .ToList();
            }
        }

        /// <summary>
        /// Operator resolution for an indeterminate print: mark it Printed without
        /// sending any bytes. Status synchronization and best-effort notification then
        /// proceed normally.
        /// </summary>
        public bool MarkAmbiguousAsPrinted(int orderId, string documentKey, DateTime nowUtc)
        {
            lock (_gate)
            {
                var job = FindJobForOrder(orderId);
                if (job == null)
                    return false;

                var record = job.Records.FirstOrDefault(item =>
                    item.State == PrintRecordState.Ambiguous &&
                    (string.IsNullOrWhiteSpace(documentKey) ||
                     string.Equals(item.DocumentKey, documentKey, StringComparison.OrdinalIgnoreCase)));

                if (record == null)
                    return false;

                record.State = PrintRecordState.Printed;
                record.PrintedAtUtc = nowUtc;
                record.NextPrintAttemptAtUtc = null;
                record.LastPrintError = "Outcome resolved manually as printed; no reprint was performed.";
                record.AmbiguityReported = true;
                record.ManuallyResolvedAsPrinted = true;
                record.StatusSynced = false;
                record.SyncAttempts = 0;
                record.SyncAbandoned = false;
                record.NextSyncAttemptAtUtc = nowUtc;
                record.LastSyncError = null;
                record.NotificationAttempted = false;
                Save(job);
                _log?.Invoke($"Order #{job.OrderId} on {DescribePrinter(record)} was marked printed manually; no reprint was performed.");
                return true;
            }
        }

        public void MarkStatusSynced(string jobId, string recordId)
        {
            lock (_gate)
            {
                Find(jobId, recordId, out var job, out var record);
                RequireState(record, PrintRecordState.Printed, "record a successful status sync");
                record.StatusSynced = true;
                record.SyncAbandoned = false;
                record.NextSyncAttemptAtUtc = null;
                record.LastSyncError = null;
                Save(job);
                RemoveIfComplete(job);
            }
        }

        public void MarkStatusSyncFailed(string jobId, string recordId, string error, DateTime nowUtc)
        {
            lock (_gate)
            {
                Find(jobId, recordId, out var job, out var record);
                RequireState(record, PrintRecordState.Printed, "record a failed status sync");
                if (record.SyncAttempts < _maxSyncAttempts)
                    record.SyncAttempts++;
                record.LastSyncError = error;

                if (record.SyncAttempts >= _maxSyncAttempts)
                {
                    var firstTimeDegraded = !record.SyncAbandoned;
                    record.SyncAbandoned = true;
                    record.NextSyncAttemptAtUtc = nowUtc.Add(PrintRetryPolicy.GetDegradedSyncDelay());

                    if (firstTimeDegraded)
                    {
                        _log?.Invoke(
                            $"Order #{job.OrderId} was printed but its backend status could not be synced after {record.SyncAttempts} attempt(s). " +
                            $"Status synchronization is degraded to a low-frequency retry every {PrintRetryPolicy.GetDegradedSyncDelay().TotalMinutes:0} minutes.");
                    }
                }
                else
                {
                    record.NextSyncAttemptAtUtc = nowUtc.Add(PrintRetryPolicy.GetSyncDelay(record.SyncAttempts));
                }

                Save(job);
            }
        }

        public void MarkNotificationAttempted(string jobId, string recordId)
        {
            lock (_gate)
            {
                Find(jobId, recordId, out var job, out var record);
                RequireState(record, PrintRecordState.Printed, "mark a notification attempted");
                record.NotificationAttempted = true;
                Save(job);
                RemoveIfComplete(job);
            }
        }

        public void RemoveIfComplete(string jobId)
        {
            lock (_gate)
            {
                if (!_jobs.TryGetValue(jobId, out var job) || !job.IsComplete())
                    return;

                _jobs.Remove(jobId);
                TryDelete(GetFilePath(job));
            }
        }

        /// <summary>
        /// Fails fast if the queue volume cannot atomically replace a document. The
        /// store deliberately has no non-atomic overwrite fallback because a crash
        /// during an in-place overwrite could corrupt or lose a paid order.
        /// </summary>
        private static void VerifyAtomicReplace(string directory, Action<string> log)
        {
            var source = Path.Combine(directory, $".atomic-write-probe-{Guid.NewGuid():N}.tmp");
            var destination = Path.Combine(directory, $".atomic-write-probe-{Guid.NewGuid():N}.json");

            try
            {
                File.WriteAllText(source, "probe");
                File.WriteAllText(destination, "probe");
                File.Replace(source, destination, null);
            }
            catch (Exception ex)
            {
                throw new IOException(
                    $"The queue directory '{directory}' must support atomic File.Replace " +
                    "(normally local NTFS). PrintingAgent cannot safely persist state on this volume.",
                    ex);
            }
            finally
            {
                try
                {
                    if (File.Exists(source))
                        File.Delete(source);
                    if (File.Exists(destination))
                        File.Delete(destination);
                }
                catch (Exception ex)
                {
                    log?.Invoke($"Could not remove the atomic-write probe from '{directory}': {ex.Message}");
                }
            }
        }

        private void Load()
        {
            CleanupTemporaryFiles();

            foreach (var file in Directory.GetFiles(_directory, "job-*.json"))
            {
                PersistedPrintJob job;
                bool changed;
                string json;

                try
                {
                    json = File.ReadAllText(file);
                }
                catch (Exception ex)
                {
                    // A locked or unreadable file is not corruption. Fail startup
                    // rather than moving potentially valid work out of the queue;
                    // the operator can fix the lock or ACL and restart.
                    throw new IOException(
                        $"Queue document '{Path.GetFileName(file)}' could not be read. Fix its permissions or close the process that is locking it, then restart PrintingAgent.",
                        ex);
                }

                try
                {
                    job = JsonConvert.DeserializeObject<PersistedPrintJob>(json, JsonSettings);
                    if (job == null || job.Records == null || job.Records.Count == 0)
                        throw new InvalidDataException("The queue document does not contain any print records.");

                    changed = Normalize(job);
                }
                catch (Exception ex)
                {
                    Quarantine(file);
                    _log?.Invoke($"Queue document '{Path.GetFileName(file)}' could not be loaded and was moved to the corrupt folder: {ex.Message}");
                    continue;
                }

                if (job.IsComplete())
                {
                    TryDelete(file);
                    continue;
                }

                if (changed)
                {
                    try
                    {
                        Save(job);

                        // A legacy document with a missing JobId/OrderId is renamed by
                        // GetFilePath. Remove the old copy only after the normalized copy
                        // is safely written, otherwise a future startup would load both.
                        var normalizedPath = GetFilePath(job);
                        if (!string.Equals(
                            Path.GetFullPath(file),
                            Path.GetFullPath(normalizedPath),
                            StringComparison.OrdinalIgnoreCase))
                        {
                            TryDelete(file);
                        }
                    }
                    catch (Exception ex)
                    {
                        // The document was readable. Keep it in memory and leave the
                        // original file in place rather than quarantining recoverable
                        // work because a normalization rewrite failed.
                        _log?.Invoke(
                            $"Queue document '{Path.GetFileName(file)}' was loaded but its normalized state could not be written: {ex.Message}");
                    }
                }

                _jobs[job.JobId] = job;
                _log?.Invoke($"Recovered queued order #{job.OrderId} ({job.Records.Count} printer job(s)).");
            }
        }

        private void CleanupTemporaryFiles()
        {
            foreach (var file in Directory.GetFiles(_directory, "job-*.tmp"))
            {
                try
                {
                    File.Delete(file);
                    _log?.Invoke($"Removed incomplete queue write '{Path.GetFileName(file)}' left by an interrupted save.");
                }
                catch (Exception ex)
                {
                    _log?.Invoke($"Could not remove incomplete queue write '{Path.GetFileName(file)}': {ex.Message}");
                }
            }

        }

        private bool Normalize(PersistedPrintJob job)
        {
            var changed = false;
            var now = DateTime.UtcNow;

            if (string.IsNullOrWhiteSpace(job.JobId) ||
                job.JobId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                job.JobId.Contains(".."))
            {
                // JobId is also part of the queue file name. Never allow a malformed
                // or tampered document to write outside the queue directory.
                job.JobId = Guid.NewGuid().ToString("N");
                changed = true;
            }

            if (job.AcceptedAtUtc == default(DateTime))
            {
                job.AcceptedAtUtc = now;
                changed = true;
            }

            for (var i = 0; i < job.Records.Count; i++)
            {
                var record = job.Records[i];
                if (record == null || record.Job == null || record.Job.PrintData == null || record.Job.Printer == null)
                    throw new InvalidDataException("The queue document contains an incomplete print record.");

                if (!Enum.IsDefined(typeof(PrintRecordState), record.State))
                    throw new InvalidDataException($"The queue document contains an unknown print state '{(int)record.State}'.");

                if (string.IsNullOrWhiteSpace(record.RecordId))
                {
                    record.RecordId = BuildRecordId(record.Job, i);
                    changed = true;
                }

                if (string.IsNullOrWhiteSpace(record.DocumentKey))
                {
                    record.DocumentKey = BuildDocumentKey(record.Job);
                    changed = true;
                }

                if (record.State == PrintRecordState.Printing)
                {
                    // The agent stopped after persisting Printing but before it could
                    // persist the physical result. Bytes may have reached the printer,
                    // so an automatic retry could duplicate the receipt. Surface the
                    // outcome for an explicit operator decision instead.
                    record.State = PrintRecordState.Ambiguous;
                    record.NextPrintAttemptAtUtc = null;
                    record.PrintedAtUtc = null;
                    record.AmbiguityReported = false;
                    record.FailureReported = false;
                    record.ManuallyResolvedAsPrinted = false;
                    record.StatusSynced = false;
                    record.SyncAttempts = 0;
                    record.SyncAbandoned = false;
                    record.NextSyncAttemptAtUtc = null;
                    record.LastSyncError = null;
                    record.NotificationAttempted = false;
                    record.LastPrintError =
                        "The agent stopped while printing. The printer may have received the document; resolve this from the local Log window.";
                    changed = true;
                }
                else if (record.State == PrintRecordState.Pending && !record.NextPrintAttemptAtUtc.HasValue)
                {
                    record.NextPrintAttemptAtUtc = now;
                    changed = true;
                }
                else if (record.State == PrintRecordState.Printed
                    && !record.StatusSynced
                    && !record.NextSyncAttemptAtUtc.HasValue)
                {
                    // This includes records whose fast sync budget was exhausted in a
                    // previous process. The persisted state is retained and the degraded
                    // hourly retry resumes after restart.
                    record.NextSyncAttemptAtUtc = now;
                    changed = true;
                }
                else if (record.State == PrintRecordState.Ambiguous && record.AmbiguityReported)
                {
                    // FailedPrints is in-memory and is lost on restart. Surface every
                    // still-ambiguous record once in each new process.
                    record.AmbiguityReported = false;
                    changed = true;
                }
                else if (record.State == PrintRecordState.Failed && record.FailureReported)
                {
                    // Same as ambiguous: the retained failed document must remain
                    // visible and manually retryable after a restart.
                    record.FailureReported = false;
                    changed = true;
                }
            }

            return changed;
        }

        private void Find(string jobId, string recordId, out PersistedPrintJob job, out PersistedPrintRecord record)
        {
            if (!_jobs.TryGetValue(jobId, out job))
                throw new InvalidOperationException($"Print job '{jobId}' was not found in the durable queue.");

            record = job.Records?.FirstOrDefault(item =>
                string.Equals(item.RecordId, recordId, StringComparison.OrdinalIgnoreCase));

            if (record == null)
                throw new InvalidOperationException($"Print record '{recordId}' was not found in job '{jobId}'.");
        }

        private static void RequireState(
            PersistedPrintRecord record,
            PrintRecordState expected,
            string action)
        {
            if (record.State != expected)
            {
                throw new InvalidOperationException(
                    $"Cannot {action} for record '{record.RecordId}': expected state {expected}, actual state {record.State}.");
            }
        }

        private void Save(PersistedPrintJob job)
        {
            var path = GetFilePath(job);
            var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var json = JsonConvert.SerializeObject(job, JsonSettings);

            try
            {
                using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, Utf8NoBom))
                {
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(true);
                }

                if (File.Exists(path))
                {
                    // File.Replace is atomic on NTFS: after a crash the queue document is
                    // either the complete old version or the complete new version. Do not
                    // fall back to a non-atomic overwrite on unsupported filesystems.
                    try
                    {
                        File.Replace(tempPath, path, null);
                    }
                    catch (PlatformNotSupportedException ex)
                    {
                        throw new IOException(
                            $"The queue directory '{_directory}' must be on a filesystem that supports atomic File.Replace (normally NTFS).",
                            ex);
                    }
                }
                else
                {
                    File.Move(tempPath, path);
                }
            }
            finally
            {
                // A failed write or replace must not leave one temp file per retry.
                // Successful File.Replace/File.Move already consumed tempPath.
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                    // Startup cleanup will retry.
                }
            }
        }

        private string GetFilePath(PersistedPrintJob job)
        {
            return Path.Combine(
                _directory,
                $"job-{job.OrderId.ToString(CultureInfo.InvariantCulture)}-{job.JobId}.json");
        }

        private void RemoveIfComplete(PersistedPrintJob job)
        {
            if (!job.IsComplete())
                return;

            _jobs.Remove(job.JobId);
            TryDelete(GetFilePath(job));
        }

        private void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Could not delete completed queue document '{Path.GetFileName(path)}': {ex.Message}");
            }
        }

        private void Quarantine(string file)
        {
            try
            {
                Directory.CreateDirectory(_corruptDirectory);
                var destination = Path.Combine(
                    _corruptDirectory,
                    $"{Path.GetFileNameWithoutExtension(file)}-{DateTime.UtcNow:yyyyMMddHHmmssfff}{Path.GetExtension(file)}");

                if (File.Exists(destination))
                    destination = destination + "." + Guid.NewGuid().ToString("N");

                File.Move(file, destination);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Could not quarantine queue document '{Path.GetFileName(file)}': {ex.Message}");
            }
        }

        private static string BuildRecordId(PrintRecord record, int index)
        {
            var printerId = record?.Printer?.Id;
            var printerPart = printerId.HasValue
                ? printerId.Value.ToString(CultureInfo.InvariantCulture)
                : "printer";

            return $"{printerPart}-{index}";
        }

        /// <summary>
        /// Stable identity for one physical document. The backend payload can filter
        /// out items already printed and therefore change record ordering; the printer
        /// identity and receipt kind do not change.
        /// </summary>
        public static string BuildDocumentKey(PrintRecord record)
        {
            var printer = record?.Printer;
            if (printer == null)
                throw new ArgumentException("A print record must contain a printer.", nameof(record));

            var kind = printer.IsDefault == true ? "default" : "sub";
            string identity;

            if (printer.Id.HasValue)
            {
                identity = "id:" + printer.Id.Value.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                identity = "addr:" + (printer.IPAddress ?? string.Empty) + ":" +
                    (string.IsNullOrWhiteSpace(printer.Port) ? "9100" : printer.Port);
            }

            return kind + "|" + identity;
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
    }
}
