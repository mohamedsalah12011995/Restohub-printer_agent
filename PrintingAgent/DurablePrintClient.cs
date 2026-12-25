using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PrintingAgent
{
    public class DurablePrintApiException : Exception
    {
        public HttpStatusCode StatusCode { get; }
        public DurablePrintApiException(HttpStatusCode status, string message) : base(message)
        { StatusCode = status; }
        public bool IsUnauthorized => StatusCode == HttpStatusCode.Unauthorized;
        public bool IsConflict => StatusCode == HttpStatusCode.Conflict;
    }

    public interface IDurablePrintApi
    {
        Task<ClaimPrintJobsResponse> ClaimAsync(int maxJobs, CancellationToken ct);
        Task<DurablePrintJob> AckAsync(Guid jobId, string leaseToken, string stage, string error, CancellationToken ct, Guid? printAttemptId = null, bool paperStarted = false);
        Task<PrintHeartbeatResponse> HeartbeatAsync(object printerStatuses, CancellationToken ct);
        Task<DurablePrintJob> RenewLeaseAsync(Guid jobId, string leaseToken,
            Guid? printAttemptId, CancellationToken ct);
    }

    /// <summary>Client for the documented backend api/PrintJobs contract.</summary>
    public class DurablePrintClient : IDurablePrintApi
    {
        private readonly HttpClient _http;
        private readonly string _baseUrl;
        private readonly Func<string> _jwt;
        private readonly Func<string> _agentCode;
        private readonly Func<StoredPrintDevice> _device;

        public DurablePrintClient(string serverUrl, string printJobsApi, Func<string> jwt,
            Func<string> agentCode, Func<StoredPrintDevice> device, HttpMessageHandler handler = null)
        {
            _baseUrl = (serverUrl ?? string.Empty).TrimEnd('/') + "/" +
                       (printJobsApi ?? "/api/PrintJobs").Trim('/');
            _jwt = jwt; _agentCode = agentCode; _device = device;
            _http = handler == null ? new HttpClient() : new HttpClient(handler);
            _http.Timeout = TimeSpan.FromSeconds(30);
        }

        public Task<ClaimPrintJobsResponse> ClaimAsync(int maxJobs, CancellationToken ct) =>
            PostAsync<ClaimPrintJobsResponse>("claim", Body(new
            {
                maxJobs = Math.Max(1, Math.Min(50, maxJobs))
            }), true, ct);

        public Task<DurablePrintJob> AckAsync(Guid jobId, string leaseToken, string stage,
            string error, CancellationToken ct, Guid? printAttemptId = null, bool paperStarted = false) =>
            PostAsync<DurablePrintJob>(jobId + "/ack", Body(new
            {
                leaseToken,
                stage,
                printAttemptId,
                paperStarted,
                error = string.IsNullOrWhiteSpace(error) ? null : Trim(error, 500)
            }), true, ct);

        public Task<PrintHeartbeatResponse> HeartbeatAsync(object printerStatuses, CancellationToken ct) =>
            PostAsync<PrintHeartbeatResponse>("heartbeat", Body(new
            {
                agentVersion = typeof(DurablePrintClient).Assembly.GetName().Version?.ToString(),
                printerStatuses
            }), true, ct);

        public Task<DurablePrintJob> RenewLeaseAsync(Guid jobId, string leaseToken,
            Guid? printAttemptId, CancellationToken ct) =>
            PostAsync<DurablePrintJob>(jobId + "/lease/renew", Body(new
            {
                leaseToken,
                printAttemptId
            }), true, ct);

        public Task<PairPrintDeviceResponse> PairAsync(string pairingCode, string deviceName, CancellationToken ct) =>
            // Never send an existing/revoked device credential on pair;
            // agentCode identifies the branch, pairing code is the secret.
            PostAsync<PairPrintDeviceResponse>("devices/pair",
                new { pairingCode, deviceName, agentCode = _agentCode?.Invoke() }, false, ct);

        private object Body(object extra)
        {
            var device = _device?.Invoke();
            var body = JObject.FromObject(extra ?? new { });
            // Compatibility mode: omit printAttemptId entirely instead of
            // sending JSON null. A backend DTO with non-nullable Guid would
            // otherwise 400 every ACK/renew and silently stop printing.
            if (body["printAttemptId"] != null &&
                (body["printAttemptId"].Type == JTokenType.Null ||
                 string.Equals((string)body["printAttemptId"],
                     Guid.Empty.ToString(), StringComparison.OrdinalIgnoreCase)))
                body.Remove("printAttemptId");
            body["agentCode"] = _agentCode?.Invoke();
            if (device != null && device.DeviceId != Guid.Empty &&
                !string.IsNullOrEmpty(device.DeviceCredential))
            {
                body["deviceId"] = device.DeviceId;
                body["deviceCredential"] = device.DeviceCredential;
            }
            return body;
        }

        private async Task<T> PostAsync<T>(string path, object body, bool authenticated, CancellationToken ct)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/" + path))
            {
                request.Content = new StringContent(
                    JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
                var jwt = authenticated ? _jwt?.Invoke() : null;
                if (!string.IsNullOrWhiteSpace(jwt))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
                using (var response = await _http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw new DurablePrintApiException(response.StatusCode,
                            "PrintJobs API HTTP " + (int)response.StatusCode + ": " + SafeMessage(text));
                    return JsonConvert.DeserializeObject<T>(text);
                }
            }
        }

        private static string SafeMessage(string text)
        {
            try
            {
                var obj = JObject.Parse(text);
                return Trim((string)obj["message"] ?? (string)obj["Message"] ?? "request failed", 300);
            }
            catch { return "request failed"; }
        }

        private static string Trim(string value, int max) =>
            value == null || value.Length <= max ? value : value.Substring(0, max);
    }
}
