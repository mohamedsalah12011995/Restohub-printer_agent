using Newtonsoft.Json;
using PrintingAgent;
using PrintingAgent.Models;
using System;
using System.Threading.Tasks;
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

    private sealed class TestHub : Hub
    {
        public Task SendTwoArg(int orderId) => Clients.Caller.SendAsync("Print", orderId, null);
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + name);
        _passed++;
        Console.WriteLine("PASS: " + name);
    }
}
