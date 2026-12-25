using Newtonsoft.Json;
using PrintingAgent;
using PrintingAgent.Models;
using System;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

internal static class Program
{
    private static int _passed;
    private const string Jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.signature_123";

    private static async Task<int> Main()
    {
        var objectResponse = JsonConvert.DeserializeObject<ApiResult>(
            "{\"header\":{\"success\":true},\"data\":{\"token\":\"" + Jwt + "\",\"userId\":7}}");
        Check(AuthTokenParser.TryExtract(objectResponse.Data, out var fromObject) && fromObject == Jwt,
            "login Data object extracts token property");

        var stringResponse = JsonConvert.DeserializeObject<ApiResult>(
            "{\"header\":{\"success\":true},\"data\":\"" + Jwt + "\"}");
        Check(AuthTokenParser.TryExtract(stringResponse.Data, out var fromString) && fromString == Jwt,
            "login Data string extracts JWT");

        Check(!AuthTokenParser.TryExtract("{\"token\":\"" + Jwt + "\"}", out _),
            "JSON object string is rejected as JWT");
        Check(!AuthTokenParser.TryExtract(null, out _), "null Data is rejected");
        Check(!AuthTokenParser.TryExtract(new { userId = 7 }, out _), "object without token is rejected");

        Check(AuthFailure.IsUnauthorized(new Exception("Response status code does not indicate success: 401 (Unauthorized).")),
            "SignalR 401 is classified as unauthorized");
        Check(!AuthFailure.IsUnauthorized(new Exception("Connection refused")),
            "network failure is not classified as unauthorized");

        await CheckPrintArityAsync();
        await CheckWorkersStartTogetherAsync();
        Check(RetryPolicy.ShouldRetry(1) && RetryPolicy.ShouldRetry(4) && !RetryPolicy.ShouldRetry(5),
            "printer retry is bounded at five attempts");
        var storedJson = JsonConvert.SerializeObject(
            new Auth("branch-code", "user@example.com", "plain-password", Jwt, true)
                .ToStored(value => "protected:" + value.Length));
        Check(!storedJson.Contains("plain-password") && !storedJson.Contains(Jwt) &&
              storedJson.Contains("ProtectedToken"),
            "stored auth contains neither password nor plain JWT");
        var restored = JsonConvert.DeserializeObject<Auth>(storedJson);
        restored.RestoreToken(_ => Jwt);
        Check(restored.Token == Jwt && restored.Password == string.Empty && !restored.IsAuth,
            "stored auth restores token in memory only and requires login");
        var dedupe = new PrintDedupe(TimeSpan.FromSeconds(5));
        var now = DateTimeOffset.UtcNow;
        Check(dedupe.TryAccept(42, now) && !dedupe.TryAccept(42, now.AddSeconds(1)) &&
              dedupe.TryAccept(43, now.AddSeconds(1)) && dedupe.TryAccept(42, now.AddSeconds(6)),
            "duplicate Print burst is ignored only inside the short window");
        Check(RetryPolicy.DelayForAttempt(1) == TimeSpan.FromSeconds(5) &&
              RetryPolicy.DelayForAttempt(2) == TimeSpan.FromSeconds(15) &&
              RetryPolicy.DelayForAttempt(3) == TimeSpan.FromSeconds(30) &&
              RetryPolicy.DelayForAttempt(4) == TimeSpan.FromSeconds(60),
            "printer retry backoff increases and is capped");

        CheckDurableQueue();
        await CheckDurableClientAsync();
        await CheckCoordinatorAsync();
        var badSettings = new Setting("/PrintingHub", "/x", "/y", "/auth", "http://example.com", "/w", "/d")
            { DurableJobsEnabled = true, PrintJobsAPI = "/api/PrintJobs", DurablePollSeconds = 1 };
        Check(SettingsValidator.Validate(badSettings).Count >= 2,
            "settings validation rejects non-HTTPS server and bad poll interval");
        var redacted = AgentLog.Redact("Bearer abc.def token=secret {\"deviceCredential\":\"cred\"}");
        Check(!redacted.Contains("abc.def") && !redacted.Contains("secret") && !redacted.Contains("cred"),
            "structured log redacts bearer/token/device credential");
        Check(DurableModePolicy.ShouldHandleLegacyPrint(false) &&
              !DurableModePolicy.ShouldHandleLegacyPrint(true) &&
              DurableModePolicy.ShouldHandleWakeup(true) &&
              !DurableModePolicy.ShouldHandleWakeup(false) &&
              !DurableModePolicy.ShouldRunLegacyWorkers(true) &&
              DurableModePolicy.ShouldRunLegacyWorkers(false) &&
              !DurableModePolicy.ShouldAllowPrintTest(true) &&
              DurableModePolicy.ShouldAllowPrintTest(false),
            "legacy workers and PrintTest are gated off in durable mode");
        var wakeup = JsonConvert.DeserializeObject<PrintJobWakeup>(
            "{\"jobId\":\"" + Guid.NewGuid() + "\",\"orderId\":7,\"version\":1}");
        Check(wakeup.OrderId == 7 && wakeup.Version == 1, "PrintJobWakeup payload parses");
        await CheckUnauthorizedPreservesQueueAsync();
        await CheckCorruptQueueAndOperatorAsync();
        await CheckSocketTimeoutAndLeaseRenewalAsync();
        var recovery = new AuthRecoveryState();
        Check(recovery.RecordUnauthorized() == TimeSpan.FromSeconds(5) &&
              recovery.RecordUnauthorized() == TimeSpan.FromSeconds(10) &&
              recovery.RecoveryNeeded, "401 recovery backs off instead of killing loops");
        recovery.RecordSuccess();
        Check(!recovery.RecoveryNeeded && recovery.Failures == 0,
            "401 recovery resets after re-login/re-pair");
        var progressDir = Path.Combine(Path.GetTempPath(), "restohub-progress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(progressDir);
        var progressPath = Path.Combine(progressDir, "q.json");
        var progressQueue = new DurablePrintQueue(progressPath);
        var progressJob = NewJob(100); progressQueue.UpsertClaimed(progressJob, DateTime.UtcNow);
        progressQueue.MarkRecordCompleted(progressJob.Id, "3|default", DateTime.UtcNow);
        var progressRecovered = new DurablePrintQueue(progressPath);
        Check(progressRecovered.IsRecordCompleted(progressJob.Id, "3|default") &&
              !progressRecovered.IsRecordCompleted(progressJob.Id, "4|category"),
            "partial multi-record progress survives restart and prevents reprinting completed record");
        Directory.Delete(progressDir, true);
        await CheckAttemptResetRecordKeyAndZeroPagesAsync();
        await CheckPaperStartedAckAndTimeoutDisposeAsync();
        await CheckAmbiguousSignalAndRetryNoPaperAsync();
        await CheckConcurrencyAuthClockPollPriorityRenewalAsync();
        await CheckTcpTransportMarkerBeforeBytesAsync();
        await CheckOperatorGateAndMarkerOnlyAckFailureAsync();
        await CheckRequirePaperStartedAckAndAttemptIdAsync();
        await CheckAckFailureLoggingAsync();
        CheckRetentionAndLightweightAmbiguousSignal();
        await CheckLeaseTokenRotationAsync();
        await CheckWhatsAppIdempotencyAndConnectTimeoutAsync();
        await CheckThreadSafeStoresAndLoopSupervisorAsync();
        await CheckPaperStartedHttpBeforeWireAndRecordCallSiteAsync();
        await CheckLoopTimeoutLifecycleDurableLogAsync();
        await CheckReturnDuplicateRiskAndWhatsAppScopeAsync();
        await CheckFinalInstantSmallItemsAsync();
        await Task.CompletedTask;
        Console.WriteLine($"PASS {_passed} checks");
        return 0;
    }

    private static async Task CheckPrintArityAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSignalR();
        await using var app = builder.Build();
        app.MapHub<TestHub>("/PrintingHub");
        await app.StartAsync();
        var server = app.GetTestServer();

        var twoArg = new TaskCompletionSource<int>();
        await using var connection = new HubConnectionBuilder()
            .WithUrl("http://localhost/PrintingHub", options =>
            {
                options.HttpMessageHandlerFactory = _ => server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();
        connection.On<int, object>("Print", (orderId, ignored) => twoArg.TrySetResult(orderId));
        await connection.StartAsync();

        await connection.InvokeAsync("SendTwoArg", 42);
        var receivedTwo = await Task.WhenAny(twoArg.Task, Task.Delay(5000)) == twoArg.Task;
        Check(receivedTwo && twoArg.Task.Result == 42, "Print(orderId, null) invokes two-argument handler");

        await app.StopAsync();
    }

    private static async Task CheckWorkersStartTogetherAsync()
    {
        var firstStarted = new TaskCompletionSource<bool>();
        var secondStarted = new TaskCompletionSource<bool>();
        var release = new TaskCompletionSource<bool>();
        var run = WorkerRunner.RunBothAsync(
            async () => { firstStarted.TrySetResult(true); await release.Task; },
            async () => { secondStarted.TrySetResult(true); await release.Task; });
        var bothStarted = await Task.WhenAny(
            Task.WhenAll(firstStarted.Task, secondStarted.Task), Task.Delay(5000));
        Check(bothStarted != null && firstStarted.Task.IsCompleted && secondStarted.Task.IsCompleted,
            "printing and retry workers start together");
        release.TrySetResult(true);
        await run;
    }

    private static void CheckDurableQueue()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-agent-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "queue.json");
        Func<string,string> protect = v => "protected:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(v));
        Func<string,string> unprotect = v => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(v.Substring(10)));
        var now = DateTime.UtcNow;
        var job = new DurablePrintJob { Id = Guid.NewGuid(), OrderId = 9, CompanyId = 1, BranchId = 2,
            PrinterId = 3, Priority = 10, PrintAttemptId = Guid.NewGuid(), LeaseToken = "lease-secret", LeaseExpiresAtUtc = now.AddMinutes(2),
            CreatedAtUtc = now, IdempotencyKey = "v1:order:9:printer:3:copy:1:reason:OrderCreated" };
        var queue = new DurablePrintQueue(path, protect, unprotect);
        Check(queue.UpsertClaimed(job, now) && !File.ReadAllText(path).Contains("lease-secret"),
            "durable queue persists claimed job without plain lease token");
        Check(queue.UpsertClaimed(job, now) && queue.Snapshot().Count == 1,
            "duplicate claimed job dedupes by id/idempotency key");
        queue.Transition(job.Id, LocalPrintStates.PrintedPendingAck, now, whatsAppPending: true);
        Check(!queue.RemoveCompleted(job.Id), "PrintedPendingAck job is not removed before ACK");
        var recovered = new DurablePrintQueue(path, protect, unprotect);
        var due = recovered.Due(now);
        Check(due.Count == 1 && due[0].State == LocalPrintStates.PrintedPendingAck &&
              recovered.LeaseToken(due[0]) == "lease-secret",
            "crash recovery keeps PrintedPendingAck for ACK retry, not reprint");
        recovered.Transition(job.Id, LocalPrintStates.PrintedAcked, now);
        Check(!recovered.RemoveCompleted(job.Id), "acked job retained while WhatsApp is pending");
        recovered.MarkWhatsAppSent(job.Id, now);
        Check(recovered.RemoveCompleted(job.Id) && recovered.Snapshot().Count == 0,
            "job removed only after Printed ACK and WhatsApp completion");
        var ambiguous = new DurablePrintJob { Id = Guid.NewGuid(), OrderId = 10, PrintAttemptId = Guid.NewGuid(), LeaseToken = "x",
            CreatedAtUtc = now, IdempotencyKey = "k2" };
        recovered.UpsertClaimed(ambiguous, now);
        recovered.Transition(ambiguous.Id, LocalPrintStates.Printing, now);
        var afterCrash = new DurablePrintQueue(path, protect, unprotect);
        Check(afterCrash.Snapshot().Single().State == LocalPrintStates.Ambiguous &&
              afterCrash.Due(now).Count == 0,
            "restart during Printing becomes Ambiguous and is not auto-reprinted");
        Directory.Delete(dir, true);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public string LastBody; public string LastAuth; public string LastUrl;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastUrl = request.RequestUri.ToString();
            LastAuth = request.Headers.Authorization?.ToString();
            LastBody = await request.Content.ReadAsStringAsync();
            if (LastUrl.EndsWith("/claim"))
                return Json("{\"jobs\":[{\"id\":\"" + Guid.NewGuid() + "\",\"orderId\":5,\"leaseToken\":\"lease-1\",\"idempotencyKey\":\"k\"}]}");
            if (LastUrl.EndsWith("/devices/pair"))
                return Json("{\"deviceId\":\"" + Guid.NewGuid() + "\",\"deviceCredential\":\"cred-1\",\"companyId\":1,\"branchId\":2,\"allowedPrinterIds\":[3],\"allowedDepartmentIds\":[],\"serverTimeUtc\":\"2026-12-25T00:00:00Z\"}");
            return Json("{\"serverTimeUtc\":\"2026-12-25T00:00:00Z\",\"pendingCount\":2,\"branchId\":2}");
        }
        private static HttpResponseMessage Json(string body) => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
    }

    private static async Task CheckDurableClientAsync()
    {
        var handler = new FakeHandler();
        var device = new StoredPrintDevice { DeviceId = Guid.NewGuid(), DeviceCredential = "device-cred" };
        var client = new DurablePrintClient("https://test.example.com/", "/api/PrintJobs",
            () => Jwt, () => "agent-code", () => device, handler);
        var claim = await client.ClaimAsync(10, CancellationToken.None);
        Check(claim.Jobs.Count == 1 && claim.Jobs[0].LeaseToken == "lease-1" &&
              handler.LastAuth == "Bearer " + Jwt && handler.LastBody.Contains("device-cred") &&
              handler.LastBody.Contains("agent-code"),
            "claim sends JWT + agentCode + device credential and parses lease");
        var attempt = Guid.NewGuid();
        await client.AckAsync(Guid.NewGuid(), "lease-1", "Printed", null,
            CancellationToken.None, attempt, true);
        Check(handler.LastBody.Contains(attempt.ToString()) && handler.LastBody.Contains("\"paperStarted\":true"),
            "ACK contract carries printAttemptId and paperStarted");
        await client.AckAsync(Guid.NewGuid(), "lease-1", "Received", null,
            CancellationToken.None, null, false);
        Check(!handler.LastBody.Contains("printAttemptId"),
            "compat ACK omits printAttemptId instead of sending JSON null");
        await client.RenewLeaseAsync(Guid.NewGuid(), "lease-1", null, CancellationToken.None);
        Check(!handler.LastBody.Contains("printAttemptId"),
            "compat lease renew omits printAttemptId instead of sending JSON null");
        await client.AckAsync(Guid.NewGuid(), "lease-1", "Received", null,
            CancellationToken.None, Guid.Empty, false);
        Check(!handler.LastBody.Contains("printAttemptId") &&
              !handler.LastBody.Contains(Guid.Empty.ToString()),
            "compat ACK omits Guid.Empty printAttemptId instead of sending 00000000");
        await client.RenewLeaseAsync(Guid.NewGuid(), "lease-1", Guid.Empty, CancellationToken.None);
        Check(!handler.LastBody.Contains("printAttemptId"),
            "compat lease renew omits Guid.Empty printAttemptId");
        await client.RenewLeaseAsync(Guid.NewGuid(), "lease-1", attempt, CancellationToken.None);
        Check(handler.LastBody.Contains(attempt.ToString()),
            "strict lease renew still carries printAttemptId Guid");
        var paired = await client.PairAsync("1234-5678", "PC", CancellationToken.None);
        Check(paired.DeviceCredential == "cred-1" && paired.ServerTimeUtc.HasValue && handler.LastAuth == null &&
              handler.LastBody.Contains("agent-code") && !handler.LastBody.Contains("device-cred"),
            "pairing is anonymous by pairing code and returns credential once");
        var stored = JsonConvert.SerializeObject(new StoredPrintDevice
            { DeviceId = paired.DeviceId, DeviceCredential = paired.DeviceCredential,
              ProtectedDeviceCredential = "protected-value" });
        Check(!stored.Contains("cred-1") && stored.Contains("protected-value"),
            "stored device JSON never contains plain credential");
    }

    private sealed class FakeApi : IDurablePrintApi
    {
        private readonly object _gate = new object();
        public Guid? RenewAttemptOverride;
        public DurablePrintJob NextJob; public int ClaimCalls; public int PrintedAckFailures;
        public bool ConflictOnReceived; public string AckFailureStage; public Guid PoisonJobId; public bool ConflictOnPrinted; public bool ConflictOnPaperStarted; public HttpStatusCode? PaperStartedFailure; public int PaperStartedFailures; public int RenewDelayMs; public Action OnPaperStarted; public bool RotateLease; public System.Collections.Generic.List<string> AckTokens = new System.Collections.Generic.List<string>(); public System.Collections.Generic.List<string> RenewTokens = new System.Collections.Generic.List<string>(); public System.Collections.Generic.List<bool> PaperStartedValues = new System.Collections.Generic.List<bool>(); public System.Collections.Generic.List<string> Stages =
            new System.Collections.Generic.List<string>();
        public Task<ClaimPrintJobsResponse> ClaimAsync(int maxJobs, CancellationToken ct)
        {
            lock (_gate)
            {
                ClaimCalls++;
                var jobs = new System.Collections.Generic.List<DurablePrintJob>();
                if (NextJob != null) { jobs.Add(NextJob); NextJob = null; }
                return Task.FromResult(new ClaimPrintJobsResponse { Jobs = jobs });
            }
        }
        public Task<DurablePrintJob> AckAsync(Guid jobId, string leaseToken, string stage, string error, CancellationToken ct, Guid? printAttemptId = null, bool paperStarted = false)
        {
            lock (_gate) { Stages.Add(stage); PaperStartedValues.Add(paperStarted); AckTokens.Add(leaseToken); }
            if (stage == "PaperStarted") OnPaperStarted?.Invoke();
            if (stage == AckFailureStage)
                throw new DurablePrintApiException(HttpStatusCode.BadRequest, "ack rejected");
            if (stage == "Received" && jobId == PoisonJobId)
                throw new InvalidOperationException("poison job");
            if (stage == "PaperStarted" && ConflictOnPaperStarted)
                throw new DurablePrintApiException(HttpStatusCode.Conflict, "stale attempt");
            if (stage == "PaperStarted" && PaperStartedFailure.HasValue && PaperStartedFailures > 0)
            { PaperStartedFailures--; throw new DurablePrintApiException(PaperStartedFailure.Value, "paper ack failed"); }
            if (stage == "Printed" && ConflictOnPrinted)
                throw new DurablePrintApiException(HttpStatusCode.Conflict, "stale lease");
            if (stage == "Received" && ConflictOnReceived)
                throw new DurablePrintApiException(HttpStatusCode.Conflict, "conflict");
            if (stage == "Printed" && PrintedAckFailures > 0)
            { PrintedAckFailures--; throw new Exception("network down"); }
            return Task.FromResult(new DurablePrintJob { Id = jobId, Status = stage == "Failed" ? "Failed" : "Printing" });
        }
        public int RenewCalls; public bool ConflictOnRenew;
        public Task<PrintHeartbeatResponse> HeartbeatAsync(object statuses, CancellationToken ct) =>
            Task.FromResult(new PrintHeartbeatResponse());
        public async Task<DurablePrintJob> RenewLeaseAsync(Guid jobId, string leaseToken,
            Guid? printAttemptId, CancellationToken ct)
        {
            int renewCall;
            lock (_gate) { RenewCalls++; renewCall = RenewCalls; RenewTokens.Add(leaseToken); }
            if (RenewDelayMs > 0) await Task.Delay(RenewDelayMs, ct);
            if (ConflictOnRenew)
                throw new DurablePrintApiException(HttpStatusCode.Conflict, "lease lost");
            return new DurablePrintJob { Id = jobId,
                LeaseToken = RotateLease ? "rotated-" + renewCall : leaseToken,
                LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(5),
                PrintAttemptId = RenewAttemptOverride ?? printAttemptId };
        }
    }

    private static DurablePrintJob NewJob(int order) => new DurablePrintJob
    {
        Id = Guid.NewGuid(), OrderId = order, CompanyId = 1, BranchId = 2, PrinterId = 3,
        Priority = 10, PrintAttemptId = Guid.NewGuid(), LeaseToken = "lease", LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(2),
        CreatedAtUtc = DateTime.UtcNow, IdempotencyKey = "k" + order
    };

    private static async Task CheckCoordinatorAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-coord-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var queue = new DurablePrintQueue(Path.Combine(dir, "q.json"));
        var api = new FakeApi { NextJob = NewJob(1), PrintedAckFailures = 1 };
        var prints = 0; var whatsApps = 0;
        var coordinator = new DurablePrintCoordinator(queue, api,
            (job, ct) => { prints++; return Task.FromResult(DurableExecutionResult.Printed(true)); },
            (job, ct) => { whatsApps++; return Task.FromResult(true); });
        await coordinator.ReconcileAsync(CancellationToken.None);
        Check(prints == 1 && whatsApps == 0 && queue.Snapshot().Single().State == LocalPrintStates.PrintedPendingAck,
            "ACK failure after printing keeps PrintedPendingAck and delays WhatsApp");
        await coordinator.ReconcileAsync(CancellationToken.None);
        Check(prints == 1 && whatsApps == 1 && queue.Snapshot().Count == 0,
            "reconnect reconciliation retries ACK/WhatsApp without reprinting");

        var conflictApi = new FakeApi { NextJob = NewJob(2), ConflictOnReceived = true };
        var conflictQueue = new DurablePrintQueue(Path.Combine(dir, "q2.json"));
        var conflictPrints = 0;
        var conflictCoordinator = new DurablePrintCoordinator(conflictQueue, conflictApi,
            (job, ct) => { conflictPrints++; return Task.FromResult(DurableExecutionResult.Printed(false)); });
        await conflictCoordinator.ReconcileAsync(CancellationToken.None);
        Check(conflictPrints == 0 && conflictQueue.Snapshot().Single().State == LocalPrintStates.Superseded,
            "claim conflict prevents duplicate printing");

        var offlineApi = new FakeApi { NextJob = NewJob(3) };
        var offlineQueue = new DurablePrintQueue(Path.Combine(dir, "q3.json"));
        var offlineCoordinator = new DurablePrintCoordinator(offlineQueue, offlineApi,
            (job, ct) => Task.FromResult(DurableExecutionResult.Failed("printer offline")));
        await offlineCoordinator.ReconcileAsync(CancellationToken.None);
        Check(offlineQueue.Snapshot().Single().State == LocalPrintStates.Failed &&
              offlineApi.Stages.Contains("Failed"),
            "offline printer sends Failed ACK for backend backoff/dead-letter");
        var poisonQueue = new DurablePrintQueue(Path.Combine(dir, "poison.json"));
        var poison = NewJob(40); var healthy = NewJob(41);
        poisonQueue.UpsertClaimed(poison, DateTime.UtcNow);
        poisonQueue.UpsertClaimed(healthy, DateTime.UtcNow);
        var poisonApi = new FakeApi { PoisonJobId = poison.Id };
        var healthyPrints = 0;
        var poisonCoordinator = new DurablePrintCoordinator(poisonQueue, poisonApi,
            (job, context) => { healthyPrints++; return Task.FromResult(DurableExecutionResult.Printed(false)); });
        await poisonCoordinator.ReconcileAsync(CancellationToken.None);
        Check(healthyPrints == 1 && poisonQueue.Snapshot().Single().Job.Id == poison.Id,
            "poison job is isolated and does not stop the branch");

        var printedConflictApi = new FakeApi { NextJob = NewJob(42), ConflictOnPrinted = true };
        var printedConflictQueue = new DurablePrintQueue(Path.Combine(dir, "printed409.json"));
        var printedConflictPrints = 0;
        var printedConflictCoordinator = new DurablePrintCoordinator(printedConflictQueue, printedConflictApi,
            async (job, context) => { await context.MarkPaperStarted(); printedConflictPrints++;
                return DurableExecutionResult.Printed(false); });
        await printedConflictCoordinator.ReconcileAsync(CancellationToken.None);
        await printedConflictCoordinator.ReconcileAsync(CancellationToken.None);
        Check(printedConflictPrints == 1 &&
              printedConflictQueue.Snapshot().Single().State == LocalPrintStates.Ambiguous,
            "409 on Printed ACK holds Ambiguous and never reprints");

        var partialApi = new FakeApi { NextJob = NewJob(4) };
        var partialQueue = new DurablePrintQueue(Path.Combine(dir, "q4.json"));
        var partialCoordinator = new DurablePrintCoordinator(partialQueue, partialApi,
            async (job, context) =>
            {
                await context.MarkPaperStarted();
                return DurableExecutionResult.Failed("socket failed after page one");
            });
        await partialCoordinator.ReconcileAsync(CancellationToken.None);
        var partial = partialQueue.Snapshot().Single();
        Check(partial.State == LocalPrintStates.Ambiguous && partial.PaperStarted &&
              !partialApi.Stages.Contains("Failed"),
            "partial page after first byte becomes Ambiguous without Failed ACK/retry");
        var partialRecovered = new DurablePrintQueue(Path.Combine(dir, "q4.json"));
        Check(partialRecovered.Snapshot().Single().State == LocalPrintStates.Ambiguous &&
              partialRecovered.Due(DateTime.UtcNow).Count == 0,
            "paper-started marker survives restart as Ambiguous");
        Directory.Delete(dir, true);
    }

    private sealed class UnauthorizedApi : IDurablePrintApi
    {
        public Task<ClaimPrintJobsResponse> ClaimAsync(int maxJobs, CancellationToken ct) =>
            throw new DurablePrintApiException(HttpStatusCode.Unauthorized, "device revoked");
        public Task<DurablePrintJob> AckAsync(Guid id, string lease, string stage, string error, CancellationToken ct, Guid? printAttemptId = null, bool paperStarted = false) =>
            throw new DurablePrintApiException(HttpStatusCode.Unauthorized, "device revoked");
        public Task<PrintHeartbeatResponse> HeartbeatAsync(object statuses, CancellationToken ct) =>
            throw new DurablePrintApiException(HttpStatusCode.Unauthorized, "device revoked");
        public Task<DurablePrintJob> RenewLeaseAsync(Guid jobId, string leaseToken,
            Guid? printAttemptId, CancellationToken ct) =>
            throw new DurablePrintApiException(HttpStatusCode.Unauthorized, "device revoked");
    }

    private static async Task CheckUnauthorizedPreservesQueueAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-401-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var queue = new DurablePrintQueue(Path.Combine(dir, "q.json"));
        var job = NewJob(99); queue.UpsertClaimed(job, DateTime.UtcNow);
        queue.Transition(job.Id, LocalPrintStates.PrintedPendingAck, DateTime.UtcNow);
        var coordinator = new DurablePrintCoordinator(queue, new UnauthorizedApi(),
            (j, ct) => Task.FromResult(DurableExecutionResult.Printed(false)));
        var unauthorized = false;
        try { await coordinator.ReconcileAsync(CancellationToken.None); }
        catch (DurablePrintApiException ex) { unauthorized = ex.IsUnauthorized; }
        Check(unauthorized && queue.Snapshot().Count == 1,
            "401/device revoke surfaces and preserves local queue");
        Directory.Delete(dir, true);
    }

    private static async Task CheckCorruptQueueAndOperatorAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "q.json");
        File.WriteAllText(path, "{not-json");
        var corrupt = new DurablePrintQueue(path);
        Check(corrupt.IsCorrupt && File.Exists(corrupt.CorruptQuarantinePath) &&
              !corrupt.UpsertClaimed(NewJob(200), DateTime.UtcNow) &&
              corrupt.Due(DateTime.UtcNow).Count == 0,
            "corrupt queue is quarantined and fails closed for claim/printing");
        Check(corrupt.AcknowledgeCorruptQueue("operator", "checked server manually", DateTime.UtcNow) &&
              !corrupt.IsCorrupt && Directory.GetFiles(dir, "*.corrupt-ack-*.json").Length == 1,
            "corrupt queue acknowledgement is explicit and audited");

        var backupPath = Path.Combine(dir, "backup.json");
        var backupQueue = new DurablePrintQueue(backupPath);
        var backupJob = NewJob(201); backupQueue.UpsertClaimed(backupJob, DateTime.UtcNow);
        File.WriteAllText(backupPath, "[]broken");
        var restored = new DurablePrintQueue(backupPath);
        Check(restored.IsCorrupt && restored.RestoreBackup() &&
              restored.Snapshot().Single().Job.Id == backupJob.Id,
            "corrupt queue can restore last-known-good backup");

        var api = new FakeApi();
        var queue = new DurablePrintQueue(Path.Combine(dir, "operator.json"));
        var ambiguous = NewJob(202); ambiguous.PrintAttemptId = Guid.NewGuid();
        queue.UpsertClaimed(ambiguous, DateTime.UtcNow);
        queue.MarkPaperStarted(ambiguous.Id, DateTime.UtcNow);
        queue.Transition(ambiguous.Id, LocalPrintStates.Ambiguous, DateTime.UtcNow);
        var coordinator = new DurablePrintCoordinator(queue, api,
            (job, context) => Task.FromResult(DurableExecutionResult.Printed(false)));
        Check(await coordinator.ReturnAmbiguousToServerAsync(
                  ambiguous.Id, "operator", "paper did not exit", CancellationToken.None) &&
              api.Stages.Contains("Returned") &&
              queue.Snapshot().Single().OperatorResolution.StartsWith("ReturnedToServerBy:"),
            "operator can return Ambiguous job to server with saved lease and audit");
        var reissued = NewJob(202); reissued.Id = ambiguous.Id;
        reissued.PrintAttemptId = Guid.NewGuid(); reissued.IdempotencyKey = ambiguous.IdempotencyKey;
        Check(queue.UpsertClaimed(reissued, DateTime.UtcNow) &&
              queue.Due(DateTime.UtcNow).Single().Job.PrintAttemptId == reissued.PrintAttemptId,
            "returned Ambiguous job can be reissued as a new print attempt");

        var printedJob = NewJob(203); printedJob.PrintAttemptId = Guid.NewGuid();
        queue.UpsertClaimed(printedJob, DateTime.UtcNow);
        queue.MarkPaperStarted(printedJob.Id, DateTime.UtcNow);
        queue.Transition(printedJob.Id, LocalPrintStates.Ambiguous, DateTime.UtcNow);
        Check(await coordinator.ResolveAmbiguousAsPrintedAsync(
                  printedJob.Id, "operator", "paper in hand", CancellationToken.None) &&
              api.Stages.Contains("Printed") &&
              queue.Snapshot().All(j => j.Job.Id != printedJob.Id),
            "operator can mark Ambiguous job printed without reprinting");
        Directory.Delete(dir, true);
    }

    private static async Task CheckSocketTimeoutAndLeaseRenewalAsync()
    {
        var marker = false;
        var writes = 0;
        using (var stream = new MemoryStream())
        {
            var outcome = await PrinterSocketWriter.WritePagesAsync(stream,
                new[] { new byte[] { 1 }, new byte[] { 2 } },
                TimeSpan.FromMilliseconds(100), CancellationToken.None,
                () => { marker = true; return Task.CompletedTask; },
                async (s, bytes, ct) =>
                {
                    writes++;
                    if (writes > 1) await Task.Delay(Timeout.Infinite, ct);
                });
            Check(marker && outcome == NetworkPrintOutcome.AmbiguousAfterPaper,
                "socket hang after paper starts times out as Ambiguous");
        }

        var dir = Path.Combine(Path.GetTempPath(), "restohub-renew-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var queue = new DurablePrintQueue(Path.Combine(dir, "q.json"));
        var api = new FakeApi { NextJob = NewJob(300) };
        var coordinator = new DurablePrintCoordinator(queue, api,
            async (job, context) =>
            {
                await context.MarkPaperStarted();
                await Task.Delay(260, context.CancellationToken);
                return DurableExecutionResult.Printed(false);
            }, null, null, TimeSpan.FromMilliseconds(50));
        await coordinator.ReconcileAsync(CancellationToken.None);
        Check(api.RenewCalls >= 2 && queue.Snapshot().Count == 0,
            "lease is renewed during a long print");
        Directory.Delete(dir, true);
    }


    private static async Task CheckAttemptResetRecordKeyAndZeroPagesAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-n1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "q.json");
        var queue = new DurablePrintQueue(path);
        var first = NewJob(400); first.PrintAttemptId = Guid.NewGuid();
        queue.UpsertClaimed(first, DateTime.UtcNow);
        queue.MarkPaperStarted(first.Id, DateTime.UtcNow);
        queue.MarkRecordCompleted(first.Id, "old-progress", DateTime.UtcNow);
        queue.Transition(first.Id, LocalPrintStates.Ambiguous, DateTime.UtcNow);
        var reissued = NewJob(400); reissued.Id = first.Id;
        reissued.IdempotencyKey = first.IdempotencyKey;
        reissued.PrintAttemptId = Guid.NewGuid();
        Check(queue.UpsertClaimed(reissued, DateTime.UtcNow), "N1 reissue with new attempt is claimable");
        var local = queue.Snapshot().Single();
        Check(!local.PaperStarted && local.PaperStartedAtUtc == null &&
              local.CompletedRecordKeys.Count == 0 && local.State == LocalPrintStates.Claimed,
            "N1 PaperStarted and attempt progress reset when PrintAttemptId changes");
        var restarted = new DurablePrintQueue(path);
        Check(restarted.Snapshot().Single().State == LocalPrintStates.Claimed &&
              restarted.Due(DateTime.UtcNow).Count == 1,
            "N1 reissued job remains due after restart instead of Ambiguous forever");
        var key1 = DurableRecordKey.For(local, 0, "3", false, 400, new[] { 1, 2 });
        var key2 = DurableRecordKey.For(local, 1, "3", false, 400, new[] { 1, 2 });
        Check(key1 != key2, "N12 two non-default records on same printer/category have unique keys");
        var marker = false;
        using (var stream = new MemoryStream())
        {
            var outcome = await PrinterSocketWriter.WritePagesAsync(stream,
                new byte[0][], TimeSpan.FromSeconds(1), CancellationToken.None,
                () => { marker = true; return Task.CompletedTask; });
        Check(outcome == NetworkPrintOutcome.FailedBeforePaper && !marker && stream.Length == 0,
                "N14 zero-page report fails before paper without marker or cut bytes");
        }
        Directory.Delete(dir, true);
    }


    private sealed class HungStream : MemoryStream
    {
        public bool Disposed;
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    private static async Task CheckPaperStartedAckAndTimeoutDisposeAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-n2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var api = new FakeApi { NextJob = NewJob(401) };
        var queue = new DurablePrintQueue(Path.Combine(dir, "q.json"));
        var stagesAtFirstByte = "";
        var coordinator = new DurablePrintCoordinator(queue, api, async (job, context) =>
        {
            await context.MarkPaperStarted();
            stagesAtFirstByte = string.Join(",", api.Stages);
            return DurableExecutionResult.Printed(false);
        });
        await coordinator.ReconcileAsync(CancellationToken.None);
        Check(stagesAtFirstByte == "Received,Printing,PaperStarted" &&
              api.PaperStartedValues[2],
            "N2 PaperStarted ACK is sent inside marker before first byte");

        var conflictApi = new FakeApi { NextJob = NewJob(402), ConflictOnPaperStarted = true };
        var conflictQueue = new DurablePrintQueue(Path.Combine(dir, "q2.json"));
        var bytesWritten = 0;
        var conflictCoordinator = new DurablePrintCoordinator(conflictQueue, conflictApi,
            async (job, context) =>
            {
                using (var stream = new MemoryStream())
                {
                    var outcome = await PrinterSocketWriter.WritePagesAsync(stream,
                        new[] { new byte[] { 1 } }, TimeSpan.FromSeconds(1),
                        context.CancellationToken, context.MarkPaperStarted,
                        (s2, bytes, ct) => { bytesWritten += bytes.Length; return Task.CompletedTask; });
                    return outcome == NetworkPrintOutcome.Printed
                        ? DurableExecutionResult.Printed(false)
                        : DurableExecutionResult.Ambiguous("marker ACK failed");
                }
            });
        await conflictCoordinator.ReconcileAsync(CancellationToken.None);
        Check(bytesWritten == 0 &&
              conflictQueue.Snapshot().Single().State == LocalPrintStates.Superseded,
            "N2 PaperStarted ACK 409 prevents any printer byte");

        var hung = new HungStream();
        var marker = false;
        var outcome2 = await PrinterSocketWriter.WritePagesAsync(hung,
            new[] { new byte[] { 1 } }, TimeSpan.FromMilliseconds(100),
            CancellationToken.None,
            () => { marker = true; return Task.CompletedTask; },
            async (stream, bytes, ct) => await Task.Delay(Timeout.Infinite));
        Check(marker && hung.Disposed && outcome2 == NetworkPrintOutcome.AmbiguousAfterPaper,
            "#3 timeout closes stream even when write ignores cancellation token");

        var markerStream = new MemoryStream();
        var markerOutcome = await PrinterSocketWriter.WritePagesAsync(markerStream,
            new[] { new byte[] { 1 } }, TimeSpan.FromSeconds(1), CancellationToken.None,
            () => { throw new InvalidOperationException("marker flush failed"); });
        Check(markerOutcome == NetworkPrintOutcome.AmbiguousAfterPaper && markerStream.Length == 0,
            "marker failure writes no byte and is not retryable Failed");
        Directory.Delete(dir, true);
    }


    private static async Task CheckAmbiguousSignalAndRetryNoPaperAsync()
    {
        var tracker = new AmbiguousSignalTracker();
        var id = Guid.NewGuid();
        Check(tracker.ShouldNotify(new[] { id }) && !tracker.ShouldNotify(new[] { id }) &&
              !tracker.ShouldNotify(new Guid[0]) && tracker.ShouldNotify(new[] { id }),
            "N6 Ambiguous signal fires once per changed job set");
        var dir = Path.Combine(Path.GetTempPath(), "restohub-n6-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "q.json");
        var queue = new DurablePrintQueue(path);
        var job = NewJob(403); job.PrintAttemptId = Guid.NewGuid();
        queue.UpsertClaimed(job, DateTime.UtcNow);
        queue.Transition(job.Id, LocalPrintStates.Printing, DateTime.UtcNow);
        var logs = new System.Collections.Generic.List<string>();
        var recovered = new DurablePrintQueue(path, null, null, (src, msg) => logs.Add(msg));
        Check(recovered.RecoveredAmbiguousCount == 1 && logs.Any(m => m.Contains("Ambiguous")) &&
              !recovered.Snapshot().Single().PaperStarted,
            "N6 restart Ambiguous is logged and counted, not silent");
        var api = new FakeApi();
        var prints = 0;
        var coordinator = new DurablePrintCoordinator(recovered, api, async (j, context) =>
        {
            await context.MarkPaperStarted(); prints++;
            return DurableExecutionResult.Printed(false);
        });
        Check(await coordinator.RetryAmbiguousNoPaperAsync(job.Id, "operator",
                  "checked printer, no paper", CancellationToken.None) && prints == 1 &&
              recovered.Snapshot().Count == 0,
            "N7 Ambiguous PaperStarted=false operator retry prints same attempt once");
        var paperJob = NewJob(404); paperJob.PrintAttemptId = Guid.NewGuid();
        recovered.UpsertClaimed(paperJob, DateTime.UtcNow);
        recovered.MarkPaperStarted(paperJob.Id, DateTime.UtcNow);
        recovered.MarkPaperWriteStarting(paperJob.Id, DateTime.UtcNow, true);
        recovered.Transition(paperJob.Id, LocalPrintStates.Ambiguous, DateTime.UtcNow);
        Check(!await coordinator.RetryAmbiguousNoPaperAsync(paperJob.Id, "operator",
                  "unsafe", CancellationToken.None) && prints == 1,
            "N7 retry is refused after paper bytes written");
        Directory.Delete(dir, true);
    }


    private static async Task CheckConcurrencyAuthClockPollPriorityRenewalAsync()
    {
        var store = new PrinterStatusStore();
        await Task.WhenAll(Enumerable.Range(0, 200).Select(i => Task.Run(() =>
        {
            store.Set("printer-" + (i % 10), "status-" + i);
            var snapshot = store.Snapshot();
            if (snapshot.Count > 10) throw new InvalidOperationException("snapshot corrupt");
        })));
        Check(store.Snapshot().Count == 10, "N3 printer statuses are concurrent-safe");

        var auth = new AuthRecoveryState();
        var promptNow = DateTime.UtcNow;
        Check(auth.ShouldPrompt(promptNow), "N4 first 401 prompt is allowed");
        auth.RecordUnauthorized(); auth.RecordPromptDismissed(promptNow);
        Check(!auth.ShouldPrompt(promptNow.AddMinutes(5)) &&
              auth.ShouldPrompt(promptNow.AddMinutes(5), manual: true) &&
              auth.ShouldPrompt(promptNow.AddMinutes(16)),
            "N4 dismissed 401 dialog has cooldown; manual tray prompt bypasses");

        var dir = Path.Combine(Path.GetTempPath(), "restohub-n9-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        // Device clock ahead: lease looks expired locally, valid on server.
        var aheadClock = new ServerClock();
        aheadClock.Update(DateTime.UtcNow.AddHours(-2), DateTime.UtcNow);
        var aheadJob = NewJob(405); aheadJob.LeaseExpiresAtUtc = DateTime.UtcNow.AddHours(-1);
        var aheadQueue = new DurablePrintQueue(Path.Combine(dir, "ahead.json"));
        var aheadPrints = 0;
        var aheadCoordinator = new DurablePrintCoordinator(aheadQueue,
            new FakeApi { NextJob = aheadJob },
            async (j, context) => { await context.MarkPaperStarted(); aheadPrints++;
                return DurableExecutionResult.Printed(false); },
            null, null, null, aheadClock);
        await aheadCoordinator.ReconcileAsync(CancellationToken.None);
        Check(aheadPrints == 1, "N9 device clock ahead does not supersede a server-valid lease");
        // Device clock behind: lease looks valid locally, expired on server.
        var behindClock = new ServerClock();
        behindClock.Update(DateTime.UtcNow.AddHours(2), DateTime.UtcNow);
        var behindJob = NewJob(406); behindJob.LeaseExpiresAtUtc = DateTime.UtcNow.AddHours(1);
        var behindQueue = new DurablePrintQueue(Path.Combine(dir, "behind.json"));
        var behindPrints = 0;
        var behindCoordinator = new DurablePrintCoordinator(behindQueue,
            new FakeApi { NextJob = behindJob },
            (j, context) => { behindPrints++; return Task.FromResult(DurableExecutionResult.Printed(false)); },
            null, null, null, behindClock);
        await behindCoordinator.ReconcileAsync(CancellationToken.None);
        Check(behindPrints == 0 &&
              behindQueue.Snapshot().Single().State == LocalPrintStates.Superseded,
            "N9 device clock behind does not print on a server-expired lease");

        var pollDelay = await DurablePollRunner.RunOnceAsync(
            () => { throw new DurablePrintApiException(HttpStatusCode.Unauthorized, "401"); },
            () => Task.FromResult(TimeSpan.FromSeconds(42)), null, null, TimeSpan.FromSeconds(15));
        var poisonDelay = await DurablePollRunner.RunOnceAsync(
            () => { throw new InvalidOperationException("poison poll"); },
            () => Task.FromResult(TimeSpan.FromSeconds(42)), _ => { }, null, TimeSpan.FromSeconds(15));
        Check(pollDelay == TimeSpan.FromSeconds(42) && poisonDelay == TimeSpan.FromSeconds(15),
            "DurablePollLoop logic survives 401 and poison exceptions");

        var priorityQueue = new DurablePrintQueue(Path.Combine(dir, "priority.json"));
        var low = NewJob(407); low.Priority = 1; low.CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5);
        var high = NewJob(408); high.Priority = 10; high.CreatedAtUtc = DateTime.UtcNow;
        priorityQueue.UpsertClaimed(low, DateTime.UtcNow);
        priorityQueue.UpsertClaimed(high, DateTime.UtcNow);
        Check(priorityQueue.Due(DateTime.UtcNow)[0].Job.Id == high.Id,
            "priority ordering puts kitchen/high priority before older low priority");

        var renewApi = new FakeApi { NextJob = NewJob(409), ConflictOnRenew = true };
        var renewQueue = new DurablePrintQueue(Path.Combine(dir, "renew-conflict.json"));
        var renewCoordinator = new DurablePrintCoordinator(renewQueue, renewApi,
            async (j, context) =>
            {
                await context.MarkPaperStarted();
                await Task.Delay(180, context.CancellationToken);
                return DurableExecutionResult.Printed(false);
            }, null, null, TimeSpan.FromMilliseconds(40));
        await renewCoordinator.ReconcileAsync(CancellationToken.None);
        Check(renewApi.RenewCalls >= 1 &&
              renewQueue.Snapshot().Single().State == LocalPrintStates.Ambiguous &&
              !renewApi.Stages.Contains("Printed"),
            "renewal conflict during printing holds Ambiguous without Printed ACK");
        Directory.Delete(dir, true);
    }


    private static async Task CheckTcpTransportMarkerBeforeBytesAsync()
    {
        // External loopback server: captures exact wire bytes and whether
        // the marker file already existed when the first byte arrived.
        var dir = Path.Combine(Path.GetTempPath(), "restohub-tcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var portFile = Path.Combine(dir, "port.txt");
        var bytesFile = Path.Combine(dir, "bytes.bin");
        var markerFile = Path.Combine(dir, "marker.txt");
        var script = Path.Combine(dir, "server.py");
        File.WriteAllText(script,
            "import socket,sys,os\n" +
            "s=socket.socket(socket.AF_INET6);s.setsockopt(socket.SOL_SOCKET,socket.SO_REUSEADDR,1)\n" +
            "s.bind(('::1',0));s.listen(1)\n" +
            "open(sys.argv[1],'w').write(str(s.getsockname()[1]))\n" +
            "c,_=s.accept();data=b'';marker=None\n" +
            "while True:\n" +
            " chunk=c.recv(4096)\n" +
            " if not chunk: break\n" +
            " if marker is None: marker=os.path.exists(sys.argv[3])\n" +
            " data+=chunk\n" +
            "open(sys.argv[2],'wb').write(data)\n" +
            "open(sys.argv[3]+'.seen','w').write(str(marker))\n");
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "python3",
            Arguments = "\"" + script + "\" \"" + portFile + "\" \"" + bytesFile + "\" \"" + markerFile + "\"",
            UseShellExecute = false, CreateNoWindow = true
        };
        using (var server = System.Diagnostics.Process.Start(psi))
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!File.Exists(portFile) && DateTime.UtcNow < deadline)
                await Task.Delay(50);
            var port = int.Parse(File.ReadAllText(portFile));
            var outcome = await TcpPrinterTransport.SendAsync("::1", port,
                new[] { new byte[] { 10, 20 }, new byte[] { 30 } },
                TimeSpan.FromSeconds(5), CancellationToken.None,
                () => { File.WriteAllText(markerFile, "paper-started"); return Task.CompletedTask; });
            Check(server.WaitForExit(10000), "TCP transport server completed print connection");
            var received = File.ReadAllBytes(bytesFile);
            Check(outcome == NetworkPrintOutcome.Printed &&
                  File.ReadAllText(markerFile + ".seen") == "True" &&
                  received.SequenceEqual(new byte[] { 10, 20, 0x0A, 0x0A, 30, 0x1D, 0x56, 0x00 }),
                "real TCP transport invokes marker before first wire byte and sends exact pages+cut");
        }
        Directory.Delete(dir, true);
    }


    private static async Task CheckOperatorGateAndMarkerOnlyAckFailureAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-32-31-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        // 3.2: true thread concurrency (barrier-released Task.Run calls),
        // not two awaits interleaved on one thread.
        var queue = new DurablePrintQueue(Path.Combine(dir, "gate.json"));
        var job = NewJob(500); job.PrintAttemptId = Guid.NewGuid();
        queue.UpsertClaimed(job, DateTime.UtcNow);
        queue.Transition(job.Id, LocalPrintStates.Ambiguous, DateTime.UtcNow);
        var api = new FakeApi { RenewDelayMs = 150 };
        var prints = 0; var whatsApps = 0;
        var coordinator = new DurablePrintCoordinator(queue, api,
            async (j, context) => { await context.MarkPaperStarted();
                Interlocked.Increment(ref prints);
                await Task.Delay(80); return DurableExecutionResult.Printed(true); },
            async (j, ct) => { Interlocked.Increment(ref whatsApps);
                await Task.Delay(80); return true; });
        using (var startGate = new ManualResetEventSlim(false))
        {
            var first = Task.Run(async () => { startGate.Wait();
                return await coordinator.RetryAmbiguousNoPaperAsync(
                    job.Id, "op-a", "no paper", CancellationToken.None); });
            var second = Task.Run(async () => { startGate.Wait();
                return await coordinator.RetryAmbiguousNoPaperAsync(
                    job.Id, "op-b", "no paper", CancellationToken.None); });
            startGate.Set();
            var results = await Task.WhenAll(first, second);
            Check(results.Count(r => r) == 1 && prints == 1 && whatsApps == 1 &&
                  queue.Snapshot().Count == 0,
                "3.2 true-thread concurrent RetryAmbiguousNoPaper calls print and WhatsApp once");
        }

        // Retry racing a live reconcile loop on another thread.
        var raceQueue = new DurablePrintQueue(Path.Combine(dir, "race.json"));
        var raceJob = NewJob(503); raceJob.PrintAttemptId = Guid.NewGuid();
        raceQueue.UpsertClaimed(raceJob, DateTime.UtcNow);
        raceQueue.Transition(raceJob.Id, LocalPrintStates.Ambiguous, DateTime.UtcNow);
        var raceApi = new FakeApi { RenewDelayMs = 60 };
        var racePrints = 0; var raceWhatsApps = 0;
        var raceCoordinator = new DurablePrintCoordinator(raceQueue, raceApi,
            async (j, context) => { await context.MarkPaperStarted();
                Interlocked.Increment(ref racePrints);
                await Task.Delay(60); return DurableExecutionResult.Printed(true); },
            async (j, ct) => { Interlocked.Increment(ref raceWhatsApps);
                await Task.Delay(60); return true; });
        using (var raceGate = new ManualResetEventSlim(false))
        {
            var retryTask = Task.Run(async () => { raceGate.Wait();
                return await raceCoordinator.RetryAmbiguousNoPaperAsync(
                    raceJob.Id, "operator", "no paper", CancellationToken.None); });
            var reconcileTask = Task.Run(async () =>
            {
                raceGate.Wait();
                for (var i = 0; i < 50 && raceQueue.Snapshot().Count > 0; i++)
                {
                    await raceCoordinator.ReconcileAsync(CancellationToken.None);
                    await Task.Delay(20);
                }
            });
            raceGate.Set();
            await Task.WhenAll(retryTask, reconcileTask);
            Check(racePrints == 1 && raceWhatsApps == 1 &&
                  raceQueue.Snapshot().Count == 0,
                "3.2 retry racing live ReconcileAsync on another thread prints once");
        }
        Check(!queue.RecordOperatorResolution(job.Id, "late", "late",
                  LocalPrintStates.Claimed, DateTime.UtcNow),
            "3.2 operator resolution transition is conditional on Ambiguous");

        // 3.1/3.3: transient PaperStarted ACK failures are marker-only,
        // remain retryable, and Superseded does not become Ambiguous.
        foreach (var status in new[] { HttpStatusCode.Unauthorized,
                     HttpStatusCode.InternalServerError, HttpStatusCode.GatewayTimeout })
        {
            var ackQueue = new DurablePrintQueue(Path.Combine(dir, status + ".json"));
            var ackJob = NewJob(501 + (int)status); ackJob.PrintAttemptId = Guid.NewGuid();
            var ackApi = new FakeApi { NextJob = ackJob, PaperStartedFailure = status,
                PaperStartedFailures = 1 };
            var ackPrints = 0;
            var ackCoordinator = new DurablePrintCoordinator(ackQueue, ackApi,
                async (j, context) => { await context.MarkPaperStarted(); ackPrints++;
                    return DurableExecutionResult.Printed(false); });
            var unauthorized = false;
            try { await ackCoordinator.ReconcileAsync(CancellationToken.None); }
            catch (DurablePrintApiException ex) { unauthorized = ex.IsUnauthorized; }
            var held = ackQueue.Snapshot().Single();
            Check(ackPrints == 0 && held.State == LocalPrintStates.Ambiguous &&
                  held.PaperMarkerWritten && !held.PaperBytesWritten &&
                  !held.PaperStartedAckAccepted &&
                  unauthorized == (status == HttpStatusCode.Unauthorized),
                "3.1 PaperStarted ACK " + (int)status + " is marker-only with zero bytes");
            Check(await ackCoordinator.RetryAmbiguousNoPaperAsync(ackJob.Id, "operator",
                      "checked: no paper", CancellationToken.None) && ackPrints == 1 &&
                  ackQueue.Snapshot().Count == 0,
                "3.1 marker-only Ambiguous retry works after PaperStarted ACK " + (int)status);
        }
        var supersededPath = Path.Combine(dir, "superseded.json");
        var supersededQueue = new DurablePrintQueue(supersededPath);
        var supersededJob = NewJob(502); supersededJob.PrintAttemptId = Guid.NewGuid();
        supersededQueue.UpsertClaimed(supersededJob, DateTime.UtcNow);
        supersededQueue.MarkPaperStarted(supersededJob.Id, DateTime.UtcNow);
        supersededQueue.Transition(supersededJob.Id, LocalPrintStates.Superseded, DateTime.UtcNow);
        var supersededRecovered = new DurablePrintQueue(supersededPath);
        Check(supersededRecovered.Snapshot().Single().State == LocalPrintStates.Superseded &&
              !supersededRecovered.Snapshot().Single().PaperBytesWritten,
            "3.3 Superseded marker-only job stays Superseded after restart");
        Directory.Delete(dir, true);
    }


    private static async Task CheckRequirePaperStartedAckAndAttemptIdAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-require-paper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var defaults = new Setting("/PrintingHub", "/x", "/y", "/auth",
            "https://example.com", "/w", "/d") { DurableJobsEnabled = true };
        Check(defaults.RequirePaperStartedAck &&
              SettingsValidator.Validate(defaults).Count == 0,
            "RequirePaperStartedAck defaults on and validates");
        defaults.RequirePaperStartedAck = false;
        Check(SettingsValidator.Validate(defaults).Count == 0,
            "RequirePaperStartedAck=false is an explicit valid compatibility mode");

        var offJob = NewJob(600); offJob.PrintAttemptId = null;
        var offApi = new FakeApi { NextJob = offJob, PaperStartedFailure = HttpStatusCode.NotImplemented,
            PaperStartedFailures = 10 };
        var offQueue = new DurablePrintQueue(Path.Combine(dir, "off.json"),
            allowMissingPrintAttemptId: true);
        var offPrints = 0;
        var offCoordinator = new DurablePrintCoordinator(offQueue, offApi,
            async (j, context) => { await context.MarkPaperStarted(); offPrints++;
                return DurableExecutionResult.Printed(false); },
            requirePaperStartedAck: false);
        await offCoordinator.ReconcileAsync(CancellationToken.None);
        Check(offPrints == 1 && !offApi.Stages.Contains("PaperStarted") &&
              offQueue.Snapshot().Count == 0 && offCoordinator.RejectedClaimCount == 0,
            "compat mode claim with printAttemptId=null prints once without PaperStarted");

        foreach (var status in new[] { HttpStatusCode.BadRequest, HttpStatusCode.NotImplemented,
                     HttpStatusCode.InternalServerError, HttpStatusCode.Conflict })
        {
            var api = new FakeApi { NextJob = NewJob(601 + (int)status),
                PaperStartedFailure = status, PaperStartedFailures = 1,
                ConflictOnPaperStarted = status == HttpStatusCode.Conflict };
            var queue = new DurablePrintQueue(Path.Combine(dir, "on-" + (int)status + ".json"));
            var prints = 0;
            var coordinator = new DurablePrintCoordinator(queue, api,
                async (j, context) => { await context.MarkPaperStarted(); prints++;
                    return DurableExecutionResult.Printed(false); });
            await coordinator.ReconcileAsync(CancellationToken.None);
            var held = queue.Snapshot().Single();
            Check(prints == 0 && !held.PaperBytesWritten &&
                  held.State == (status == HttpStatusCode.Conflict
                      ? LocalPrintStates.Superseded : LocalPrintStates.Ambiguous),
                "RequirePaperStartedAck=true blocks bytes on PaperStarted " + (int)status);
        }

        var nullJob = NewJob(700); nullJob.PrintAttemptId = null;
        var nullApi = new FakeApi { NextJob = nullJob };
        var nullQueue = new DurablePrintQueue(Path.Combine(dir, "null-attempt.json"));
        var nullPrints = 0; var nullLogs = new System.Collections.Generic.List<string>();
        var nullSignals = new System.Collections.Generic.List<string>();
        var nullCoordinator = new DurablePrintCoordinator(nullQueue, nullApi,
            (j, context) => { nullPrints++; return Task.FromResult(DurableExecutionResult.Printed(false)); },
            log: (source, message) => nullLogs.Add(message),
            claimRejected: reason => nullSignals.Add(reason));
        await nullCoordinator.ReconcileAsync(CancellationToken.None);
        Check(nullPrints == 0 && nullQueue.Snapshot().Count == 0 && nullApi.Stages.Count == 0 &&
              nullCoordinator.RejectedClaimCount == 1 &&
              nullCoordinator.LastRejectedClaimReason == "missing-print-attempt-id" &&
              nullSignals.SequenceEqual(new[] { "missing-print-attempt-id" }) &&
              nullLogs.Any(x => x.Contains("reason=missing-print-attempt-id") &&
                                x.Contains("rejectedClaims=1")),
            "strict claim printAttemptId=null is rejected audibly with log counter and UI signal");

        // Compat Ambiguous/null: same claim never auto-reprints and
        // retry-no-paper is refused; Return -> claim(null) is the exit.
        var ambJob = NewJob(701); ambJob.PrintAttemptId = null;
        var ambApi = new FakeApi { NextJob = ambJob };
        var ambQueue = new DurablePrintQueue(Path.Combine(dir, "compat-ambiguous.json"),
            allowMissingPrintAttemptId: true);
        var ambPrints = 0;
        var ambSignals = new System.Collections.Generic.List<string>();
        var ambCoordinator = new DurablePrintCoordinator(ambQueue, ambApi,
            async (j, context) => { await context.MarkPaperStarted(); ambPrints++;
                return ambPrints == 1
                    ? DurableExecutionResult.Ambiguous("socket failed after bytes")
                    : DurableExecutionResult.Printed(false); },
            requirePaperStartedAck: false,
            claimRejected: reason => ambSignals.Add(reason));
        await ambCoordinator.ReconcileAsync(CancellationToken.None);
        var sameClaim = NewJob(701); sameClaim.Id = ambJob.Id;
        sameClaim.PrintAttemptId = null; sameClaim.IdempotencyKey = ambJob.IdempotencyKey;
        ambApi.NextJob = sameClaim;
        await ambCoordinator.ReconcileAsync(CancellationToken.None);
        var sameClaim2 = NewJob(701); sameClaim2.Id = ambJob.Id;
        sameClaim2.PrintAttemptId = null; sameClaim2.IdempotencyKey = ambJob.IdempotencyKey;
        ambApi.NextJob = sameClaim2;
        await ambCoordinator.ReconcileAsync(CancellationToken.None);
        Check(ambPrints == 1 && ambQueue.Snapshot().Single().State == LocalPrintStates.Ambiguous &&
              ambCoordinator.LastRejectedClaimReason == "ambiguous-same-attempt" &&
              ambCoordinator.RejectedClaimCount == 0 && ambSignals.Count == 0 &&
              !await ambCoordinator.RetryAmbiguousNoPaperAsync(ambJob.Id, "operator",
                  "no paper", CancellationToken.None) &&
              ambCoordinator.LastOperatorRefusalReason != null &&
              ambCoordinator.LastOperatorRefusalReason.Contains("Paper bytes"),
            "compat Ambiguous null-attempt never auto-reprints; routine same-attempt poll raises no counter/tray signal");
        // Marker-only null attempt: retry refusal must name the real cause.
        var reasonJob = NewJob(704); reasonJob.PrintAttemptId = null;
        var reasonQueue = new DurablePrintQueue(Path.Combine(dir, "compat-retry-reason.json"),
            allowMissingPrintAttemptId: true);
        var reasonCoordinator = new DurablePrintCoordinator(reasonQueue,
            new FakeApi { NextJob = reasonJob },
            (j, context) => Task.FromResult(DurableExecutionResult.Ambiguous("marker only")),
            requirePaperStartedAck: false);
        await reasonCoordinator.ReconcileAsync(CancellationToken.None);
        Check(!await reasonCoordinator.RetryAmbiguousNoPaperAsync(reasonJob.Id, "operator",
                  "no paper", CancellationToken.None) &&
              reasonCoordinator.LastOperatorRefusalReason.Contains("no printAttemptId") &&
              reasonCoordinator.LastOperatorRefusalReason.Contains("Return-to-server") &&
              reasonCoordinator.LastOperatorRefusalReason.Contains("Mark-printed"),
            "compat retry refusal explains missing printAttemptId and Return/Mark-printed exits");
        Check(await ambCoordinator.ReturnAmbiguousToServerAsync(ambJob.Id, "operator",
                  "checked: return for reissue", CancellationToken.None,
                  confirmDuplicateRisk: true) &&
              ambQueue.Snapshot().Single().State == LocalPrintStates.Superseded &&
              ambApi.Stages.Last() == "Returned" && ambApi.PaperStartedValues.Last(),
            "compat Ambiguous null-attempt can Return to server with paperStarted=true after bytes");
        var markerJob = NewJob(703); markerJob.PrintAttemptId = null;
        var markerApi = new FakeApi { NextJob = markerJob };
        var markerQueue = new DurablePrintQueue(Path.Combine(dir, "compat-marker-return.json"),
            allowMissingPrintAttemptId: true);
        var markerCoordinator = new DurablePrintCoordinator(markerQueue, markerApi,
            (j, context) => Task.FromResult(DurableExecutionResult.Ambiguous("marker only")),
            requirePaperStartedAck: false);
        await markerCoordinator.ReconcileAsync(CancellationToken.None);
        Check(await markerCoordinator.ReturnAmbiguousToServerAsync(markerJob.Id, "operator",
                  "zero bytes written", CancellationToken.None) &&
              markerApi.Stages.Last() == "Returned" && !markerApi.PaperStartedValues.Last(),
            "Return sends paperStarted=false for marker-only zero-byte job");
        var reissuedNull = NewJob(701); reissuedNull.Id = ambJob.Id;
        reissuedNull.PrintAttemptId = null; reissuedNull.IdempotencyKey = ambJob.IdempotencyKey;
        ambApi.NextJob = reissuedNull;
        await ambCoordinator.ReconcileAsync(CancellationToken.None);
        Check(ambPrints == 2 && ambQueue.Snapshot().Count == 0,
            "compat Returned job reclaimed with attempt=null resets markers and prints once");

        var markJob = NewJob(702); markJob.PrintAttemptId = null;
        var markApi = new FakeApi { NextJob = markJob };
        var markQueue = new DurablePrintQueue(Path.Combine(dir, "compat-mark.json"),
            allowMissingPrintAttemptId: true);
        var markCoordinator = new DurablePrintCoordinator(markQueue, markApi,
            async (j, context) => { await context.MarkPaperStarted();
                return DurableExecutionResult.Ambiguous("paper in hand"); },
            requirePaperStartedAck: false);
        await markCoordinator.ReconcileAsync(CancellationToken.None);
        Check(await markCoordinator.ResolveAmbiguousAsPrintedAsync(markJob.Id, "operator",
                  "paper in hand", CancellationToken.None) &&
              markQueue.Snapshot().Count == 0,
            "compat Ambiguous null-attempt can be marked printed");
        Directory.Delete(dir, true);
    }


    private static async Task CheckAckFailureLoggingAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-ack-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (var stage in new[] { "Received", "Printing", "Failed" })
        {
            var job = NewJob(900 + stage.Length);
            var logs = new System.Collections.Generic.List<string>();
            var coordinator = new DurablePrintCoordinator(
                new DurablePrintQueue(Path.Combine(dir, stage + ".json")),
                new FakeApi { NextJob = job, AckFailureStage = stage },
                (j, context) => Task.FromResult(DurableExecutionResult.Failed("offline")),
                log: (source, message) => logs.Add(message));
            await coordinator.ReconcileAsync(CancellationToken.None);
            Check(logs.Any(x => x.Contains("ACK failed") && x.Contains("stage=" + stage) &&
                                x.Contains("HTTP 400") && x.Contains(job.Id.ToString()) &&
                                x.Contains("order=" + job.OrderId)),
                "ACK failure is durably logged with job/order/stage/status: " + stage);
        }
        Directory.Delete(dir, true);
    }

    private static void CheckRetentionAndLightweightAmbiguousSignal()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-retention-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var queue = new DurablePrintQueue(Path.Combine(dir, "q.json"));
        var now = DateTime.UtcNow;
        LocalPrintJob Add(string state, double ageDays, bool whatsAppPending = false)
        {
            var job = NewJob(800 + queue.Snapshot().Count);
            queue.UpsertClaimed(job, now.AddDays(-ageDays));
            queue.Transition(job.Id, state, now.AddDays(-ageDays),
                whatsAppPending: whatsAppPending);
            return queue.Get(job.Id);
        }
        var failed = Add(LocalPrintStates.Failed, 8);
        var superseded = Add(LocalPrintStates.Superseded, 8);
        var deadRecent = Add(LocalPrintStates.DeadLetter, 8);
        var deadOld = Add(LocalPrintStates.DeadLetter, 31);
        var ambiguous = Add(LocalPrintStates.Ambiguous, 365);
        var printedPendingWhatsApp = Add(LocalPrintStates.PrintedAcked, 365, true);
        Check(queue.AmbiguousJobIds().SequenceEqual(new[] { ambiguous.Job.Id }),
            "N8 Ambiguous poll signal uses lightweight IDs without queue Snapshot clone");
        Check(queue.PruneTerminal(now) == 3 &&
              queue.Get(failed.Job.Id) == null && queue.Get(superseded.Job.Id) == null &&
              queue.Get(deadOld.Job.Id) == null && queue.Get(deadRecent.Job.Id) != null &&
              queue.Get(ambiguous.Job.Id) != null &&
              queue.Get(printedPendingWhatsApp.Job.Id) != null,
            "N8 retention prunes old terminal jobs but keeps Ambiguous/DeadLetter audit/WhatsApp pending");
        Directory.Delete(dir, true);
    }


    private static async Task CheckLeaseTokenRotationAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-lease-rotate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var queue = new DurablePrintQueue(Path.Combine(dir, "q.json"));
        var job = NewJob(900); job.LeaseToken = "initial";
        var api = new FakeApi { NextJob = job, RotateLease = true };
        var coordinator = new DurablePrintCoordinator(queue, api,
            async (j, context) =>
            {
                await Task.Delay(170, context.CancellationToken);
                await context.MarkPaperStarted();
                await Task.Delay(120, context.CancellationToken);
                return DurableExecutionResult.Printed(false);
            }, null, null, TimeSpan.FromMilliseconds(40));
        await coordinator.ReconcileAsync(CancellationToken.None);
        var paperIndex = api.Stages.IndexOf("PaperStarted");
        Check(api.RenewTokens.Count >= 2 && api.RenewTokens[0] == "initial" &&
              api.RenewTokens[1] == "rotated-1" &&
              paperIndex >= 0 && api.AckTokens[paperIndex].StartsWith("rotated-") &&
              api.AckTokens.Last().StartsWith("rotated-") && queue.Snapshot().Count == 0,
            "3.5 renew may rotate lease token; ACK/renew always use latest queue token");
        Directory.Delete(dir, true);
    }


    private static async Task CheckWhatsAppIdempotencyAndConnectTimeoutAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-whatsapp-connect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "q.json");
        var queue = new DurablePrintQueue(path);
        var job = NewJob(1000);
        var api = new FakeApi { NextJob = job };
        var keys = new System.Collections.Generic.List<string>();
        var persistedBeforeSend = false;
        var coordinator = new DurablePrintCoordinator(queue, api,
            async (j, context) => { await context.MarkPaperStarted();
                return DurableExecutionResult.Printed(true); },
            (j, ct) =>
            {
                keys.Add(j.WhatsAppIdempotencyKey);
                persistedBeforeSend = File.ReadAllText(path).Contains(j.WhatsAppIdempotencyKey);
                if (keys.Count == 1)
                    throw new InvalidOperationException("crash after WhatsApp send, before MarkSent");
                return Task.FromResult(true);
            });
        await coordinator.ReconcileAsync(CancellationToken.None);
        var recovered = new DurablePrintQueue(path);
        var recoveredCoordinator = new DurablePrintCoordinator(recovered, api,
            (j, context) => Task.FromResult(DurableExecutionResult.Printed(true)),
            (j, ct) => { keys.Add(j.WhatsAppIdempotencyKey); return Task.FromResult(true); });
        await recoveredCoordinator.ReconcileAsync(CancellationToken.None);
        Check(keys.Count == 2 && keys[0] == keys[1] && persistedBeforeSend &&
              keys[0].Contains(job.Id.ToString()) && recovered.Snapshot().Count == 0,
            "N13 WhatsApp idempotency key is persisted before send and stable after crash/restart");

        var settings = new Setting("/PrintingHub", "/x", "/y", "/auth",
            "https://example.com", "/w", "/d") { DurableJobsEnabled = true };
        Check(settings.PrinterConnectTimeoutSeconds == 3 &&
              SettingsValidator.Validate(settings).Count == 0,
            "3.4 printer connect timeout defaults to 3s separately from write timeout");
        var closed = false;
        var started = DateTime.UtcNow;
        var connected = await TcpPrinterTransport.ConnectBoundedAsync(
            () => Task.Delay(Timeout.Infinite), TimeSpan.FromMilliseconds(200),
            CancellationToken.None, () => closed = true);
        Check(!connected && closed &&
              DateTime.UtcNow - started < TimeSpan.FromSeconds(3),
            "3.4 offline printer connect fails on short connect timeout, not write timeout");
        Directory.Delete(dir, true);
    }


    private static async Task CheckThreadSafeStoresAndLoopSupervisorAsync()
    {
        var logs = new ConcurrentLogStore<string>(100);
        await Task.WhenAll(Enumerable.Range(0, 1000).Select(i => Task.Run(() =>
        {
            logs.Add("log-" + i);
            var snapshot = logs.Snapshot();
            if (snapshot.Count > 100) throw new InvalidOperationException("log store unbounded");
        })));
        Check(logs.Count == 100 && logs.Snapshot().Count == 100,
            "N3 logs/status store is concurrent-safe and bounded");

        var logoCache = new LogoCache();
        var loads = 0;
        var logos = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ =>
            logoCache.GetOrAddAsync("company|branch|url", async () =>
            {
                Interlocked.Increment(ref loads);
                await Task.Delay(20);
                return new byte[] { 1, 2, 3 };
            })));
        Check(loads == 1 && logos.All(x => x.Length == 3),
            "N3 logo cache is concurrent-safe with one loader per key");

        var gate = new SingleFlightGate();
        Check(gate.TryEnter() && !gate.TryEnter() && gate.IsRunning,
            "N11 duplicate InitSignalR start is ignored while running");
        gate.Exit();
        Check(gate.TryEnter(), "N11 InitSignalR gate releases after loop failure/stop");
        gate.Exit();

        var otherCancelled = false;
        var supervisorThrew = false;
        try
        {
            await LoopSupervisor.RunAsync(new Func<CancellationToken, Task>[]
            {
                async ct => { await Task.Delay(30, ct); throw new InvalidOperationException("poll died"); },
                async ct =>
                {
                    try { await Task.Delay(Timeout.Infinite, ct); }
                    catch (OperationCanceledException) { otherCancelled = true; throw; }
                }
            }, CancellationToken.None);
        }
        catch (InvalidOperationException) { supervisorThrew = true; }
        Check(supervisorThrew && otherCancelled,
            "N11 one loop fault cancels survivor instead of Task.WhenAll hanging");

        Exception logged = null;
        var safe = await SafeAsync.RunAsync(
            () => { throw new InvalidOperationException("pair failed"); },
            ex => logged = ex);
        Check(!safe && logged != null,
            "N10 async-void UI chain failures are logged, not unhandled crashes");
    }


    private static async Task CheckLoopTimeoutLifecycleDurableLogAsync()
    {
        // D2: HttpClient timeout (TaskCanceledException) with a live stop
        // token is transient; the next heartbeat succeeds.
        var heartbeatCalls = 0; var heartbeatLogs = new System.Collections.Generic.List<string>();
        using (var cts = new CancellationTokenSource())
        {
            var firstDelay = await DurableHeartbeatRunner.RunOnceAsync(
                () => { heartbeatCalls++; throw new TaskCanceledException("HttpClient timeout"); },
                () => Task.FromResult(TimeSpan.FromSeconds(42)),
                ex => heartbeatLogs.Add(ex.Message), TimeSpan.FromSeconds(15), cts.Token);
            var secondDelay = await DurableHeartbeatRunner.RunOnceAsync(
                () => { heartbeatCalls++; return Task.CompletedTask; },
                () => Task.FromResult(TimeSpan.FromSeconds(42)),
                ex => heartbeatLogs.Add(ex.Message), TimeSpan.FromSeconds(15), cts.Token);
            var pollTimeoutDelay = await DurablePollRunner.RunOnceAsync(
                () => { throw new TaskCanceledException("HttpClient timeout"); },
                () => Task.FromResult(TimeSpan.FromSeconds(42)),
                ex => heartbeatLogs.Add(ex.Message), null,
                TimeSpan.FromSeconds(15), cts.Token);
            cts.Cancel();
            var stopThrew = false;
            try
            {
                await DurableHeartbeatRunner.RunOnceAsync(
                    () => { throw new TaskCanceledException("stop"); },
                    () => Task.FromResult(TimeSpan.FromSeconds(42)), null,
                    TimeSpan.FromSeconds(15), cts.Token);
            }
            catch (OperationCanceledException) { stopThrew = true; }
            Check(heartbeatCalls == 2 && firstDelay == TimeSpan.FromSeconds(15) &&
                  secondDelay == TimeSpan.FromSeconds(15) &&
                  pollTimeoutDelay == TimeSpan.FromSeconds(15) && stopThrew &&
                  heartbeatLogs.Any(x => x.Contains("Heartbeat timed out")),
                "D2 heartbeat/poll HTTP timeout continues loop; only stop token ends it");
        }

        // D3: Start during Stop waits for exit, then enters; duplicate
        // Start while running remains ignored.
        var lifecycle = new AgentLifecycleGate();
        Check(lifecycle.TryEnter() && !lifecycle.TryEnter(),
            "D3 duplicate Start while running is ignored");
        var stopTask = lifecycle.BeginStop();
        var startDuringStop = Task.Run(async () =>
        {
            await lifecycle.WaitForExitAsync();
            return lifecycle.TryEnter();
        });
        await Task.Delay(50);
        Check(lifecycle.IsStopRequested && !stopTask.IsCompleted &&
              !startDuringStop.IsCompleted,
            "D3 Stop waits for loops and Start during Stop is not dropped");
        lifecycle.Exit();
        await stopTask;
        Check(await startDuringStop && lifecycle.IsRunning &&
              !lifecycle.IsStopRequested,
            "D3 Start after Stop exit enters a fresh lifecycle");
        lifecycle.Exit();

        // D5: coordinator sink writes ring and durable AgentLog delegate.
        var ring = new System.Collections.Generic.List<string>();
        var durable = new System.Collections.Generic.List<string>();
        var sink = CompositeLogSink.Create(
            (source, message) => ring.Add(source + ":" + message),
            (source, message) => durable.Add(source + ":" + message));
        sink("DurablePrint", "Ambiguous after paper started");
        sink("DurablePrint", "Operator retry");
        Check(ring.SequenceEqual(durable) && durable.Count == 2,
            "D5 coordinator log reaches durable AgentLog, not ring only");
    }


    private static async Task CheckReturnDuplicateRiskAndWhatsAppScopeAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-d4-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var queue = new DurablePrintQueue(Path.Combine(dir, "q.json"));
        var job = NewJob(1200);
        queue.UpsertClaimed(job, DateTime.UtcNow);
        queue.MarkPaperStarted(job.Id, DateTime.UtcNow);
        queue.MarkPaperWriteStarting(job.Id, DateTime.UtcNow, true);
        queue.Transition(job.Id, LocalPrintStates.Ambiguous, DateTime.UtcNow);
        var api = new FakeApi();
        var logs = new System.Collections.Generic.List<string>();
        var coordinator = new DurablePrintCoordinator(queue, api,
            (j, context) => Task.FromResult(DurableExecutionResult.Printed(false)),
            log: (source, message) => logs.Add(message));
        Check(!await coordinator.ReturnAmbiguousToServerAsync(job.Id, "operator",
                  "return it", CancellationToken.None) &&
              queue.Snapshot().Single().State == LocalPrintStates.Ambiguous &&
              !api.Stages.Contains("Returned") &&
              logs.Any(x => x.Contains("duplicate-risk confirmation required")),
            "D4 Return with PaperBytesWritten=YES is refused without explicit duplicate-risk confirmation");
        Check(await coordinator.ReturnAmbiguousToServerAsync(job.Id, "operator",
                  "checked printer", CancellationToken.None, confirmDuplicateRisk: true) &&
              queue.Snapshot().Single().State == LocalPrintStates.Superseded &&
              queue.Snapshot().Single().OperatorNote.Contains("DUPLICATE-RISK CONFIRMED"),
            "D4 Return with bytes succeeds only with explicit confirmation and audit note");

        var keyA = queue.EnsureWhatsAppIdempotencyKey(job.Id, DateTime.UtcNow, "+201000000001");
        var keyAAgain = queue.EnsureWhatsAppIdempotencyKey(job.Id, DateTime.UtcNow, "+201000000001");
        var keyB = queue.EnsureWhatsAppIdempotencyKey(job.Id, DateTime.UtcNow, "+201000000002");
        Check(keyA == keyAAgain && keyA != keyB &&
              !keyA.Contains("201000000001") && keyA.Contains("recipient-"),
            "WhatsApp idempotency key is recipient-scoped, stable, and contains no phone plaintext");

        // Renew must not change attempt; agent logs and keeps claimed attempt.
        var renewQueue = new DurablePrintQueue(Path.Combine(dir, "renew.json"));
        var renewJob = NewJob(1201);
        var renewApi = new FakeApi { NextJob = renewJob, RenewAttemptOverride = Guid.NewGuid() };
        var renewLogs = new System.Collections.Generic.List<string>();
        var renewCoordinator = new DurablePrintCoordinator(renewQueue, renewApi,
            async (j, context) =>
            {
                await Task.Delay(170, context.CancellationToken);
                await context.MarkPaperStarted();
                return DurableExecutionResult.Printed(false);
            }, null, (source, message) => renewLogs.Add(message),
            TimeSpan.FromMilliseconds(40));
        await renewCoordinator.ReconcileAsync(CancellationToken.None);
        Check(renewLogs.Any(x => x.Contains("renew changed printAttemptId")) &&
              renewQueue.Snapshot().Count == 0,
            "renew printAttemptId change is contract violation; agent keeps claimed attempt");
        Directory.Delete(dir, true);
    }


    private static async Task CheckPaperStartedHttpBeforeWireAndRecordCallSiteAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-wire-order-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var sequence = 0; var ackSequence = 0; var byteSequence = 0;
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.IPv6Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using (var client = await listener.AcceptTcpClientAsync())
            using (var stream = client.GetStream())
            {
                var buffer = new byte[64];
                var read = await stream.ReadAsync(buffer, 0, buffer.Length);
                if (read > 0) byteSequence = Interlocked.Increment(ref sequence);
                while (await stream.ReadAsync(buffer, 0, buffer.Length) > 0) { }
            }
        });
        try
        {
            var api = new FakeApi { NextJob = NewJob(1100),
                OnPaperStarted = () => ackSequence = Interlocked.Increment(ref sequence) };
            var queue = new DurablePrintQueue(Path.Combine(dir, "q.json"));
            var coordinator = new DurablePrintCoordinator(queue, api,
                async (j, context) =>
                {
                    var outcome = await TcpPrinterTransport.SendAsync("::1", port,
                        new[] { new byte[] { 10, 20 } }, TimeSpan.FromSeconds(5),
                        context.CancellationToken, context.MarkPaperStarted,
                        TimeSpan.FromSeconds(2));
                    return outcome == NetworkPrintOutcome.Printed
                        ? DurableExecutionResult.Printed(false)
                        : DurableExecutionResult.Ambiguous("wire failed");
                });
            await coordinator.ReconcileAsync(CancellationToken.None);
            await server;
            Check(ackSequence > 0 && byteSequence > ackSequence && queue.Snapshot().Count == 0,
                "PaperStarted HTTP ACK completes before first byte on real TCP wire");

            var local = new LocalPrintJob { Job = NewJob(1101) };
            var keys = DurableRecordKeys.ForRecords(local, new[]
            {
                new DurableRecordDescriptor { PrinterKey = "3", IsDefault = false,
                    OrderId = 1101, ItemIds = new System.Collections.Generic.List<int> { 1, 2 } },
                new DurableRecordDescriptor { PrinterKey = "3", IsDefault = false,
                    OrderId = 1101, ItemIds = new System.Collections.Generic.List<int> { 1, 2 } }
            });
            Check(keys.Count == 2 && keys[0] != keys[1],
                "N12 record call-site keys differ for two same-printer/category records");
        }
        finally { listener.Stop(); Directory.Delete(dir, true); }
    }

    private sealed class TestHub : Hub
    {
        public Task SendTwoArg(int orderId) => Clients.Caller.SendAsync("Print", orderId, null);
    }


    private static async Task CheckFinalInstantSmallItemsAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "restohub-final-small-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        // Guid.Empty = absent in compat (prints once), missing in strict.
        var emptyCompatJob = NewJob(1001); emptyCompatJob.PrintAttemptId = Guid.Empty;
        var emptyCompatQueue = new DurablePrintQueue(Path.Combine(dir, "empty-compat.json"),
            allowMissingPrintAttemptId: true);
        var emptyPrints = 0;
        var emptyCoordinator = new DurablePrintCoordinator(emptyCompatQueue,
            new FakeApi { NextJob = emptyCompatJob },
            async (j, context) => { await context.MarkPaperStarted(); emptyPrints++;
                return DurableExecutionResult.Printed(false); },
            requirePaperStartedAck: false);
        await emptyCoordinator.ReconcileAsync(CancellationToken.None);
        Check(emptyPrints == 1 && emptyCompatQueue.Snapshot().Count == 0,
            "compat claim printAttemptId=Guid.Empty is treated as absent and prints once");
        var emptyStrictJob = NewJob(1002); emptyStrictJob.PrintAttemptId = Guid.Empty;
        var emptyStrictQueue = new DurablePrintQueue(Path.Combine(dir, "empty-strict.json"));
        Check(!emptyStrictQueue.TryUpsertClaimed(emptyStrictJob, DateTime.UtcNow, out var emptyReason) &&
              emptyReason == "missing-print-attempt-id",
            "strict claim printAttemptId=Guid.Empty is rejected as missing");

        // Gate-held operator action shows its own reason, not a stale one.
        var gateJob = NewJob(1003);
        var gateQueue = new DurablePrintQueue(Path.Combine(dir, "gate.json"));
        gateQueue.UpsertClaimed(gateJob, DateTime.UtcNow);
        gateQueue.Transition(gateJob.Id, LocalPrintStates.Ambiguous, DateTime.UtcNow);
        var gateCoordinator = new DurablePrintCoordinator(gateQueue, new FakeApi(),
            (j, context) => Task.FromResult(DurableExecutionResult.Printed(false)));
        Check(!await gateCoordinator.RetryAmbiguousNoPaperAsync(Guid.NewGuid(),
                  "operator", "note", CancellationToken.None) &&
              gateCoordinator.LastOperatorRefusalReason.Contains("not Ambiguous"),
            "operator refusal reason is set for non-Ambiguous job");
        Check(gateQueue.TryBeginOperatorResolution(gateJob.Id), "operator gate can be held for test");
        Check(!await gateCoordinator.RetryAmbiguousNoPaperAsync(gateJob.Id,
                  "operator", "note", CancellationToken.None) &&
              gateCoordinator.LastOperatorRefusalReason.Contains("already in progress"),
            "double-click/gate-held retry shows in-progress reason, not stale reason");
        gateQueue.EndOperatorResolution(gateJob.Id);

        // already-printed-locally re-offers signal once, then dedupe.
        var printedJob = NewJob(1004);
        var printedApi = new FakeApi { NextJob = printedJob };
        var printedQueue = new DurablePrintQueue(Path.Combine(dir, "printed.json"));
        var printedSignals = new System.Collections.Generic.List<string>();
        var printedPrints = 0;
        var printedCoordinator = new DurablePrintCoordinator(printedQueue, printedApi,
            async (j, context) => { await context.MarkPaperStarted(); printedPrints++;
                return DurableExecutionResult.Printed(true); },
            sendWhatsApp: (j, ct) => Task.FromResult(false),
            claimRejected: reason => printedSignals.Add(reason));
        await printedCoordinator.ReconcileAsync(CancellationToken.None);
        for (var i = 0; i < 3; i++)
        {
            var again = NewJob(1004); again.Id = printedJob.Id;
            again.PrintAttemptId = printedJob.PrintAttemptId;
            again.IdempotencyKey = printedJob.IdempotencyKey;
            printedApi.NextJob = again;
            await printedCoordinator.ReconcileAsync(CancellationToken.None);
        }
        Check(printedPrints == 1 && printedCoordinator.RejectedClaimCount == 1 &&
              printedSignals.SequenceEqual(new[] { "already-printed-locally" }),
            "already-printed-locally re-offers dedupe counter/tray while WhatsApp pending");

        // Printed ACK failure is logged; job stays PrintedPendingAck.
        var printedAckJob = NewJob(1005);
        var printedAckLogs = new System.Collections.Generic.List<string>();
        var printedAckCoordinator = new DurablePrintCoordinator(
            new DurablePrintQueue(Path.Combine(dir, "printed-ack.json")),
            new FakeApi { NextJob = printedAckJob, AckFailureStage = "Printed" },
            async (j, context) => { await context.MarkPaperStarted();
                return DurableExecutionResult.Printed(false); },
            log: (source, message) => printedAckLogs.Add(message));
        await printedAckCoordinator.ReconcileAsync(CancellationToken.None);
        Check(printedAckLogs.Any(x => x.Contains("ACK failed") && x.Contains("stage=Printed") &&
                  x.Contains("HTTP 400") && x.Contains(printedAckJob.Id.ToString())),
            "Printed ACK failure is logged with job/order/stage/status");

        // Returned failure is logged, clear to operator, stays Ambiguous.
        var returnJob = NewJob(1006);
        var returnQueue = new DurablePrintQueue(Path.Combine(dir, "return.json"));
        returnQueue.UpsertClaimed(returnJob, DateTime.UtcNow);
        returnQueue.Transition(returnJob.Id, LocalPrintStates.Ambiguous, DateTime.UtcNow);
        var returnLogs = new System.Collections.Generic.List<string>();
        var returnCoordinator = new DurablePrintCoordinator(returnQueue,
            new FakeApi { AckFailureStage = "Returned" },
            (j, context) => Task.FromResult(DurableExecutionResult.Printed(false)),
            log: (source, message) => returnLogs.Add(message));
        Check(!await returnCoordinator.ReturnAmbiguousToServerAsync(returnJob.Id,
                  "operator", "return it", CancellationToken.None) &&
              returnQueue.Snapshot().Single().State == LocalPrintStates.Ambiguous &&
              returnCoordinator.LastOperatorRefusalReason.Contains("remains Ambiguous") &&
              returnLogs.Any(x => x.Contains("ACK failed") && x.Contains("stage=Returned") &&
                  x.Contains("HTTP 400")),
            "Returned failure is logged, operator-clear, and job remains Ambiguous");

        // AgentLog rotation + retention are bounded.
        var logDir = Path.Combine(dir, "logs"); Directory.CreateDirectory(logDir);
        var oldLog = Path.Combine(logDir, "agent-20200101.jsonl");
        File.WriteAllText(oldLog, "old");
        File.SetLastWriteTimeUtc(oldLog, DateTime.UtcNow.AddDays(-30));
        var logPath = Path.Combine(logDir, "agent-20261226.jsonl");
        for (var i = 0; i < 8; i++)
            AgentLog.WriteTo(logPath, "Test", new string('x', 200), 300, 2, 14);
        Check(!File.Exists(oldLog) && File.Exists(logPath) &&
              Directory.GetFiles(logDir, "agent-*.jsonl*").Length <= 3,
            "AgentLog rotates at size cap, keeps bounded backups, prunes old daily logs");

        Directory.Delete(dir, true);
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + name);
        _passed++;
        Console.WriteLine("PASS: " + name);
    }
}
