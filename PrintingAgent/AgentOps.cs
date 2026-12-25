using Newtonsoft.Json;
using System;
using System.Collections.Generic;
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
        public bool RecoveryNeeded => Failures > 0;
        public TimeSpan RecordUnauthorized()
        {
            Failures++;
            var seconds = Math.Min(60, 5 * (1 << Math.Min(4, Failures - 1)));
            return TimeSpan.FromSeconds(seconds);
        }
        public void RecordSuccess() => Failures = 0;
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

        public static void Write(string source, string message)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
                    var line = JsonConvert.SerializeObject(new
                    {
                        tsUtc = DateTime.UtcNow,
                        source,
                        message = Redact(message)
                    });
                    File.AppendAllText(LogPath, line + Environment.NewLine);
                }
            }
            catch { /* logging must never break printing */ }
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
}
