using Newtonsoft.Json;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace PrintingAgent
{
    public static class DurableModePolicy
    {
        public static bool ShouldHandleLegacyPrint(bool durableEnabled) => !durableEnabled;
        public static bool ShouldHandleWakeup(bool durableEnabled) => durableEnabled;
        public static bool ShouldRunLegacyWorkers(bool durableEnabled) => !durableEnabled;
        public static bool ShouldAllowPrintTest(bool durableEnabled) => !durableEnabled;
    }

    /// <summary>401 recovery state: loops stay alive with bounded backoff.</summary>
    public class AuthRecoveryState
    {
        public int Failures { get; private set; }
        public DateTime? LastPromptDismissedUtc { get; private set; }
        public bool RecoveryNeeded => Failures > 0;
        public bool ShouldPrompt(DateTime nowUtc, bool manual = false)
        {
            if (manual) return true;
            return !LastPromptDismissedUtc.HasValue ||
                   nowUtc - LastPromptDismissedUtc.Value >= TimeSpan.FromMinutes(15);
        }
        public void RecordPromptDismissed(DateTime nowUtc) =>
            LastPromptDismissedUtc = nowUtc;
        public TimeSpan RecordUnauthorized()
        {
            Failures++;
            var seconds = Math.Min(60, 5 * (1 << Math.Min(4, Failures - 1)));
            return TimeSpan.FromSeconds(seconds);
        }
        public void RecordSuccess() { Failures = 0; LastPromptDismissedUtc = null; }
    }

    public static class SettingsValidator
    {
        public static List<string> Validate(Setting setting)
        {
            var errors = new List<string>();
            if (setting == null) { errors.Add("Settings are missing."); return errors; }
            if (!Uri.TryCreate(setting.ServerURL, UriKind.Absolute, out var server) ||
                (server.Scheme != Uri.UriSchemeHttps &&
                 !(server.Scheme == Uri.UriSchemeHttp && server.IsLoopback)))
                errors.Add("ServerURL must be HTTPS (HTTP only for loopback).");
            RequirePath(errors, setting.SignalrURL, "SignalrURL");
            RequirePath(errors, setting.GetOrderRecipeAPI, "GetOrderRecipeAPI");
            RequirePath(errors, setting.UpdateOrderPrintingStatusAPI, "UpdateOrderPrintingStatusAPI");
            RequirePath(errors, setting.AuthAPI, "AuthAPI");
            if (setting.DurableJobsEnabled)
            {
                RequirePath(errors, setting.PrintJobsAPI, "PrintJobsAPI");
                if (setting.DurablePollSeconds < 5 || setting.DurablePollSeconds > 120)
                    errors.Add("DurablePollSeconds must be between 5 and 120.");
                if (setting.PrinterWriteTimeoutSeconds < 1 || setting.PrinterWriteTimeoutSeconds > 120)
                    errors.Add("PrinterWriteTimeoutSeconds must be between 1 and 120.");
                if (setting.PrinterConnectTimeoutSeconds < 1 || setting.PrinterConnectTimeoutSeconds > 30)
                    errors.Add("PrinterConnectTimeoutSeconds must be between 1 and 30.");
            }
            return errors;
        }

        private static void RequirePath(List<string> errors, string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Contains("REPLACE_WITH"))
                errors.Add(name + " is not configured.");
        }
    }

    /// <summary>Structured JSON-lines file log with secret redaction.</summary>
    public static class AgentLog
    {
        private static readonly object Gate = new object();
        public static string LogPath
        {
            get
            {
                var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(root, "RestoHub", "PrintingAgent", "logs",
                    "agent-" + DateTime.UtcNow.ToString("yyyyMMdd") + ".jsonl");
            }
        }

        public static string Redact(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            value = Regex.Replace(value,
                "(?i)(bearer\\s+)[A-Za-z0-9._~+/=-]+", "$1[redacted]");
            value = Regex.Replace(value,
                "(?i)\"(token|password|deviceCredential|leaseToken|pairingCode)\"\\s*:\\s*\"[^\"]*\"",
                "\"$1\":\"[redacted]\"");
            value = Regex.Replace(value,
                "(?i)(token|password|deviceCredential|leaseToken|pairingCode)=[^\\s&]+",
                "$1=[redacted]");
            return value;
        }

        public const long MaxLogBytes = 5 * 1024 * 1024;
        public const int MaxRotatedFiles = 5;
        public const int RetentionDays = 14;

        public static void Write(string source, string message)
        {
            try
            {
                lock (Gate) WriteTo(LogPath, source, message,
                    MaxLogBytes, MaxRotatedFiles, RetentionDays);
            }
            catch { /* logging must never break printing */ }
        }

        /// <summary>Bounded append: rotate at maxBytes, keep a few backups,
        /// prune old daily files. Separated for behavioral tests.</summary>
        public static void WriteTo(string path, string source, string message,
            long maxBytes, int maxRotatedFiles, int retentionDays)
        {
            var directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            RotateIfNeeded(path, maxBytes, maxRotatedFiles);
            var line = JsonConvert.SerializeObject(new
            {
                tsUtc = DateTime.UtcNow,
                source,
                message = Redact(message)
            });
            File.AppendAllText(path, line + Environment.NewLine);
            PruneOldLogs(directory, retentionDays);
        }

        private static void RotateIfNeeded(string path, long maxBytes, int keep)
        {
            if (maxBytes <= 0 || keep <= 0 || !File.Exists(path) ||
                new FileInfo(path).Length < maxBytes) return;
            var oldest = path + "." + keep;
            if (File.Exists(oldest)) File.Delete(oldest);
            for (var i = keep - 1; i >= 1; i--)
            {
                var from = path + "." + i;
                if (File.Exists(from)) File.Move(from, path + "." + (i + 1));
            }
            File.Move(path, path + ".1");
        }

        private static void PruneOldLogs(string directory, int retentionDays)
        {
            if (retentionDays <= 0 || !Directory.Exists(directory)) return;
            var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
            foreach (var file in Directory.GetFiles(directory, "agent-*.jsonl*"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file);
                }
                catch { /* best effort; logging must never break printing */ }
            }
        }
    }



    /// <summary>Thread-safe printer status snapshot for print/heartbeat threads.</summary>
    public class PrinterStatusStore
    {
        private readonly ConcurrentDictionary<string, string> _statuses =
            new ConcurrentDictionary<string, string>();
        public void Set(string key, string value)
        {
            if (!string.IsNullOrEmpty(key)) _statuses[key] = value;
        }
        public Dictionary<string, string> Snapshot() =>
            new Dictionary<string, string>(_statuses);
    }

    /// <summary>Server-clock offset learned from heartbeat/claim/ACK responses.</summary>
    public class ServerClock
    {
        private long _offsetTicks;
        public TimeSpan Offset => TimeSpan.FromTicks(Interlocked.Read(ref _offsetTicks));
        public bool Update(DateTime serverTimeUtc, DateTime localNowUtc)
        {
            if (serverTimeUtc == default(DateTime)) return false;
            var offset = DateTime.SpecifyKind(serverTimeUtc, DateTimeKind.Utc) - localNowUtc;
            if (offset.Duration() > TimeSpan.FromHours(24)) return false;
            Interlocked.Exchange(ref _offsetTicks, offset.Ticks);
            return true;
        }
        public DateTime ServerNow(DateTime localNowUtc) => localNowUtc + Offset;
    }

    /// <summary>One durable poll iteration, extracted from WinForms for tests.</summary>
    public static class DurablePollRunner
    {
        public static async Task<TimeSpan> RunOnceAsync(
            Func<Task> reconcile,
            Func<Task<TimeSpan>> unauthorized,
            Action<Exception> log,
            Action success,
            TimeSpan normalDelay, CancellationToken token = default(CancellationToken))
        {
            try
            {
                await reconcile().ConfigureAwait(false);
                success?.Invoke();
                return normalDelay;
            }
            catch (DurablePrintApiException ex) when (ex.IsUnauthorized)
            {
                return await unauthorized().ConfigureAwait(false);
            }
            catch (OperationCanceledException ex)
            {
                // HttpClient.Timeout also surfaces as TaskCanceledException.
                // Only the agent's own stop token may end the loop.
                if (token.IsCancellationRequested) throw;
                log?.Invoke(ex);
                return normalDelay;
            }
            catch (Exception ex)
            {
                log?.Invoke(ex);
                return normalDelay;
            }
        }
    }

    /// <summary>One heartbeat iteration; transient HTTP timeout is not stop.</summary>
    public static class DurableHeartbeatRunner
    {
        public static async Task<TimeSpan> RunOnceAsync(
            Func<Task> heartbeat,
            Func<Task<TimeSpan>> unauthorized,
            Action<Exception> log,
            TimeSpan normalDelay,
            CancellationToken token)
        {
            try
            {
                await heartbeat().ConfigureAwait(false);
                return normalDelay;
            }
            catch (DurablePrintApiException ex) when (ex.IsUnauthorized)
            {
                return await unauthorized().ConfigureAwait(false);
            }
            catch (OperationCanceledException ex)
            {
                if (token.IsCancellationRequested) throw;
                log?.Invoke(new TimeoutException(
                    "Heartbeat timed out; loop continues.", ex));
                return normalDelay;
            }
            catch (Exception ex)
            {
                log?.Invoke(ex);
                return normalDelay;
            }
        }
    }

    /// <summary>Writes one log event to both in-memory ring and durable file.</summary>
    public static class CompositeLogSink
    {
        public static Action<string, string> Create(
            Action<string, string> ring, Action<string, string> durable) =>
            (source, message) => { ring?.Invoke(source, message); durable?.Invoke(source, message); };
    }

    /// <summary>
    /// Start/stop lifecycle: Stop marks stopping and can await loop exit;
    /// Start during stopping waits for exit, then may enter. Duplicate Start
    /// while running (not stopping) remains a no-op.
    /// </summary>
    public class AgentLifecycleGate
    {
        private readonly object _gate = new object();
        private bool _running;
        private bool _stopRequested;
        private TaskCompletionSource<bool> _exited;
        public bool IsRunning { get { lock (_gate) return _running; } }
        public bool IsStopRequested { get { lock (_gate) return _stopRequested; } }
        public bool TryEnter()
        {
            lock (_gate)
            {
                if (_running) return false;
                _running = true;
                _stopRequested = false;
                _exited = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                return true;
            }
        }
        public Task BeginStop()
        {
            lock (_gate)
            {
                _stopRequested = true;
                return _running && _exited != null ? _exited.Task : Task.CompletedTask;
            }
        }
        public Task WaitForExitAsync()
        {
            lock (_gate)
                return _running && _exited != null ? _exited.Task : Task.CompletedTask;
        }
        public void Exit()
        {
            TaskCompletionSource<bool> exited;
            lock (_gate)
            {
                _running = false;
                exited = _exited;
                _exited = null;
            }
            exited?.TrySetResult(true);
        }
    }

    /// <summary>Proactive Ambiguous signal: notify once per changed job set.</summary>
    public class AmbiguousSignalTracker
    {
        private string _lastKey = string.Empty;
        public bool ShouldNotify(System.Collections.Generic.IEnumerable<Guid> jobIds)
        {
            var key = string.Join(",", (jobIds ?? Enumerable.Empty<Guid>())
                .OrderBy(id => id).Select(id => id.ToString()));
            if (key == _lastKey) return false;
            _lastKey = key;
            return key.Length > 0;
        }
        public void Reset() => _lastKey = string.Empty;
    }

    /// <summary>Unique durable progress key for one record occurrence.</summary>
    public static class DurableRecordKey
    {
        public static string For(LocalPrintJob local, int recordIndex,
            string printerKey, bool isDefault, int orderId,
            System.Collections.Generic.IEnumerable<int> itemIds)
        {
            var items = itemIds == null ? string.Empty :
                string.Join(",", itemIds.OrderBy(id => id));
            return string.Join("|", new[]
            {
                local?.Job?.Id.ToString() ?? string.Empty,
                local?.Job?.PrintAttemptId?.ToString() ?? string.Empty,
                recordIndex.ToString(),
                printerKey ?? string.Empty,
                isDefault ? "default" : "category",
                orderId.ToString(),
                items
            });
        }
    }

    /// <summary>Bounded thread-safe in-memory log/status store.</summary>
    public class ConcurrentLogStore<T>
    {
        private readonly object _gate = new object();
        private readonly List<T> _items = new List<T>();
        private readonly int _capacity;
        public ConcurrentLogStore(int capacity = 1000) { _capacity = Math.Max(1, capacity); }
        public int Count { get { lock (_gate) return _items.Count; } }
        public void Add(T item)
        {
            lock (_gate)
            {
                _items.Add(item);
                if (_items.Count > _capacity)
                    _items.RemoveRange(0, _items.Count - _capacity);
            }
        }
        public List<T> Snapshot() { lock (_gate) return new List<T>(_items); }
        public bool Remove(T item) { lock (_gate) return _items.Remove(item); }
    }

    /// <summary>Concurrent logo cache; one loader per key, faults evicted.</summary>
    public class LogoCache
    {
        private readonly ConcurrentDictionary<string, Lazy<Task<byte[]>>> _cache =
            new ConcurrentDictionary<string, Lazy<Task<byte[]>>>();
        public int Count => _cache.Count;
        public async Task<byte[]> GetOrAddAsync(string key, Func<Task<byte[]>> loader)
        {
            var lazy = _cache.GetOrAdd(key, _ =>
                new Lazy<Task<byte[]>>(loader, LazyThreadSafetyMode.ExecutionAndPublication));
            try { return await lazy.Value.ConfigureAwait(false); }
            catch
            {
                ((IDictionary<string, Lazy<Task<byte[]>>>)_cache)
                    .Remove(new KeyValuePair<string, Lazy<Task<byte[]>>>(key, lazy));
                throw;
            }
        }
    }

    /// <summary>Idempotent initialization gate (second caller is a no-op).</summary>
    public class SingleFlightGate
    {
        private int _running;
        public bool IsRunning => Volatile.Read(ref _running) == 1;
        public bool TryEnter() => Interlocked.Exchange(ref _running, 1) == 0;
        public void Exit() => Interlocked.Exchange(ref _running, 0);
    }

    /// <summary>
    /// Supervises long-running loops: first fault/completion cancels the
    /// others instead of Task.WhenAll hanging forever on the survivor.
    /// </summary>
    public static class LoopSupervisor
    {
        public static async Task RunAsync(
            IEnumerable<Func<CancellationToken, Task>> loops, CancellationToken ct)
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var tasks = loops.Select(loop => Task.Run(() => loop(linked.Token))).ToList();
                var first = await Task.WhenAny(tasks).ConfigureAwait(false);
                if (!ct.IsCancellationRequested) linked.Cancel();
                try { await Task.WhenAll(tasks).ConfigureAwait(false); }
                catch { if (!ct.IsCancellationRequested) throw; }
                if (!ct.IsCancellationRequested && first.Status == TaskStatus.RanToCompletion)
                    throw new InvalidOperationException("A supervised loop completed unexpectedly.");
            }
        }
    }

    /// <summary>async-void UI boundary: log instead of crashing the agent.</summary>
    public static class SafeAsync
    {
        public static async Task<bool> RunAsync(Func<Task> action, Action<Exception> log)
        {
            try { await action().ConfigureAwait(false); return true; }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex) { log?.Invoke(ex); return false; }
        }
    }

    public class DurableRecordDescriptor
    {
        public string PrinterKey { get; set; }
        public bool IsDefault { get; set; }
        public int OrderId { get; set; }
        public List<int> ItemIds { get; set; }
    }

    /// <summary>Call-site record-key construction, compiled in harness.</summary>
    public static class DurableRecordKeys
    {
        public static List<string> ForRecords(LocalPrintJob local,
            IEnumerable<DurableRecordDescriptor> records) =>
            (records ?? Enumerable.Empty<DurableRecordDescriptor>())
                .Select((record, index) => DurableRecordKey.For(local, index,
                    record.PrinterKey, record.IsDefault, record.OrderId, record.ItemIds))
                .ToList();
    }
}
