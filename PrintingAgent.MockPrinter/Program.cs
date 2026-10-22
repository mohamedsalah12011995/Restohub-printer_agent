using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PrintingAgent.MockPrinter
{
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            var options = new MockPrinterOptions
            {
                OutputDirectory = Path.Combine(Environment.CurrentDirectory, "MockPrinterCaptures")
            };

            if (!TryParseArguments(args, options))
                return 2;

            var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (sender, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cts.Cancel();
            };

            try
            {
                using (var server = new MockPrinterServer(options))
                {
                    await server.StartAsync(cts.Token).ConfigureAwait(false);

                    Console.WriteLine("Mock printer listening on 127.0.0.1:" + server.Port);
                    Console.WriteLine("Capture directory: " + server.OutputDirectory);
                    Console.WriteLine("Use this printer target in an isolated test branch: 127.0.0.1:" + server.Port);
                    Console.WriteLine("This endpoint records TCP bytes only; it cannot confirm physical printing.");
                    Console.WriteLine("Press Ctrl+C to stop.");

                    try
                    {
                        await Task.Delay(Timeout.Infinite, cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested)
                    {
                    }

                    await server.StopAsync().ConfigureAwait(false);

                    Console.WriteLine("Stopped. Captured " + server.CaptureCount + " connection(s).");
                    foreach (var capture in server.Captures)
                    {
                        Console.WriteLine(
                            "  " + capture.ConnectionId +
                            " bytes=" + capture.ByteCount +
                            " outcome=" + capture.TransportOutcome +
                            " file=" + Path.GetFileName(capture.CaptureFile));
                    }

                    return 0;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Mock printer failed: " + ex.Message);
                return 1;
            }
        }

        private static bool TryParseArguments(string[] args, MockPrinterOptions options)
        {
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                switch (arg)
                {
                    case "--help":
                    case "-h":
                        PrintUsage();
                        return false;

                    case "--port":
                        if (!TryReadInt(args, ref i, out var port))
                            return false;
                        options.Port = port;
                        break;

                    case "--output":
                        if (!TryReadValue(args, ref i, out var output))
                            return false;
                        options.OutputDirectory = output;
                        break;

                    case "--delay-ms":
                        if (!TryReadInt(args, ref i, out var delayMs))
                            return false;
                        options.AcceptDelay = TimeSpan.FromMilliseconds(delayMs);
                        break;

                    case "--drop-after-bytes":
                        if (!TryReadInt(args, ref i, out var dropAfter))
                            return false;
                        options.DropAfterBytes = dropAfter;
                        break;

                    case "--close-immediately":
                        options.CloseImmediately = true;
                        break;

                    default:
                        Console.Error.WriteLine("Unknown argument: " + arg);
                        PrintUsage();
                        return false;
                }
            }

            if (options.Port < 0 || options.Port > 65535)
            {
                Console.Error.WriteLine("--port must be between 0 and 65535.");
                return false;
            }

            if (options.AcceptDelay < TimeSpan.Zero)
            {
                Console.Error.WriteLine("--delay-ms cannot be negative.");
                return false;
            }

            if (options.DropAfterBytes.HasValue && options.DropAfterBytes.Value <= 0)
            {
                Console.Error.WriteLine("--drop-after-bytes must be greater than zero.");
                return false;
            }

            return true;
        }

        private static bool TryReadValue(string[] args, ref int index, out string value)
        {
            if (index + 1 >= args.Length)
            {
                Console.Error.WriteLine("Missing value for " + args[index] + ".");
                value = null;
                return false;
            }

            value = args[++index];
            return true;
        }

        private static bool TryReadInt(string[] args, ref int index, out int value)
        {
            value = 0;
            if (!TryReadValue(args, ref index, out var text))
                return false;

            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                Console.Error.WriteLine("Invalid integer for " + args[index - 1] + ": " + text);
                return false;
            }

            return true;
        }

        private static void PrintUsage()
        {
            Console.WriteLine("Test-only loopback TCP printer capture server.");
            Console.WriteLine();
            Console.WriteLine("Usage:");
            Console.WriteLine("  PrintingAgent.MockPrinter.exe [--port 19100] [--output <directory>]");
            Console.WriteLine("      [--delay-ms <milliseconds>] [--drop-after-bytes <count>]");
            Console.WriteLine("      [--close-immediately]");
            Console.WriteLine();
            Console.WriteLine("The server always binds to 127.0.0.1. It never listens on the LAN.");
            Console.WriteLine("Capturing bytes does not prove that a physical printer produced a receipt.");
        }
    }
}
