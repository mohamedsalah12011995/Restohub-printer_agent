using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PrintingAgent.Models;
using PrintingAgent.MockPrinter;
using PrintingAgent.Printing;
using Xunit;

namespace PrintingAgent.Tests
{
    /// <summary>
    /// Local end-to-end pipeline without a backend or physical printer:
    /// durable queue -> report rendering -> ESC/POS conversion -> loopback TCP
    /// capture -> printed state -> status-sync callback.
    /// </summary>
    public sealed class LocalPrintPipelineTests
    {
        [Fact]
        public async Task QueuedJobPrintsAndSynchronizesThroughLoopbackTransport()
        {
            using var temp = new TempDirectory();
            using var server = new MockPrinterServer(new MockPrinterOptions
            {
                Port = 0,
                OutputDirectory = Path.Combine(temp.Path, "captures")
            });
            await server.StartAsync();

            var record = TestData.CreateRecord(orderId: 800, isDefault: true);
            record.Printer.IPAddress = "127.0.0.1";
            record.Printer.Port = server.Port.ToString();

            var store = new PrintJobStore(Path.Combine(temp.Path, "queue"));
            var accepted = store.Accept(
                800,
                new[] { record },
                Convert.FromBase64String(RdlcTestReport.OnePixelPngBase64),
                "agent-test",
                TestData.Now);

            Assert.NotNull(accepted);

            var statusClient = new FakeStatusClient { Succeed = true };
            var observer = new FakeObserver();
            var logs = new List<string>();
            var coordinator = new PrintJobCoordinator(
                store,
                new LoopbackReportExecutor(),
                statusClient,
                observer,
                log: logs.Add,
                utcNow: () => TestData.Now,
                idleDelay: TimeSpan.FromMilliseconds(10));

            var worked = await coordinator.ProcessDueAsync(TestData.Now);

            Assert.True(worked);
            Assert.True(
                statusClient.Calls == 1,
                "Expected one status sync, observed " + statusClient.Calls +
                ". Logs: " + string.Join(" | ", logs));
            Assert.Equal(1, observer.Succeeded);
            Assert.Empty(store.GetAll());

            var captures = await server.WaitForCaptureCountAsync(
                2,
                TimeSpan.FromSeconds(30));
            var dataCapture = Assert.Single(captures, c => c.ByteCount > 0);
            Assert.True(dataCapture.ByteCount > 100);
            Assert.False(dataCapture.PhysicalPrintConfirmed);

            var bytes = File.ReadAllBytes(dataCapture.CaptureFile);
            Assert.Equal(
                new byte[] { 0x1D, 0x76, 0x30, 0x00 },
                bytes.Take(4).ToArray());
            Assert.Equal(
                new byte[] { 0x1D, 0x56, 0x00 },
                bytes.Skip(bytes.Length - 3).ToArray());
        }

        private sealed class LoopbackReportExecutor : IPrintExecutor
        {
            public async Task<bool> PrintAsync(
                PrintRecord job,
                byte[] logoBytes,
                CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    var report = RdlcTestReport.Create(job, logoBytes);
                    var printer = new NetworkRDLCPrinter(
                        job.Printer.IPAddress,
                        int.Parse(job.Printer.Port),
                        Main.GetReportSize(job));

                    try
                    {
                        return await printer.Print(report);
                    }
                    finally
                    {
                        printer.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        "Loopback report executor failed: " + ex,
                        ex);
                }
            }
        }
    }
}
