using Newtonsoft.Json;
using PrintingAgent;
using PrintingAgent.Models;
using System;
using System.Threading.Tasks;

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

        await Task.CompletedTask;
        Console.WriteLine($"PASS {_passed} checks");
        return 0;
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + name);
        _passed++;
        Console.WriteLine("PASS: " + name);
    }
}
