using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using PrintingAgent.MockPrinter;
using Xunit;

namespace PrintingAgent.Tests
{
    public sealed class NetworkRDLCPrinterTests
    {
        [Fact]
        public async Task SendsRenderedEscPosRasterBytesToLoopbackMockPrinter()
        {
            using var temp = new TempDirectory();
            using var server = new MockPrinterServer(new MockPrinterOptions
            {
                Port = 0,
                OutputDirectory = temp.Path
            });
            await server.StartAsync();

            var record = TestData.CreateRecord(orderId: 700);
            var logo = Convert.FromBase64String(RdlcTestReport.OnePixelPngBase64);
            var report = RdlcTestReport.Create(record, logo);
            var printer = new NetworkRDLCPrinter(
                "127.0.0.1",
                server.Port,
                Main.GetReportSize(record));

            bool printed;
            try
            {
                printed = await printer.Print(report);
            }
            finally
            {
                printer.Dispose();
            }

            Assert.True(printed);

            var captures = await server.WaitForCaptureCountAsync(
                2,
                TimeSpan.FromSeconds(30));

            // The transport first opens a short-lived reachability probe and then
            // opens a second connection for the actual document.
            Assert.Equal(2, captures.Count);
            Assert.Single(captures, c => c.ByteCount == 0);
            var dataCapture = Assert.Single(captures, c => c.ByteCount > 0);

            Assert.True(dataCapture.ByteCount > 100);
            Assert.Equal("bytes-received", dataCapture.TransportOutcome);
            Assert.False(dataCapture.PhysicalPrintConfirmed);
            Assert.Contains("does not prove", dataCapture.PhysicalPrintNote);

            var bytes = File.ReadAllBytes(dataCapture.CaptureFile);
            Assert.True(bytes.Length > 100);
            Assert.Equal(
                new byte[] { 0x1D, 0x76, 0x30, 0x00 },
                bytes.Take(4).ToArray());
            Assert.Equal(
                new byte[] { 0x1D, 0x56, 0x00 },
                bytes.Skip(bytes.Length - 3).ToArray());
            Assert.Contains((byte)0x0A, bytes);
        }

        [Fact]
        public async Task UnreachablePrinterPortReturnsFalseWithoutStartingAWrite()
        {
            var port = GetUnusedLoopbackPort();

            var record = TestData.CreateRecord(orderId: 701);
            var logo = Convert.FromBase64String(RdlcTestReport.OnePixelPngBase64);
            var report = RdlcTestReport.Create(record, logo);
            var printer = new NetworkRDLCPrinter(
                "127.0.0.1",
                port,
                Main.GetReportSize(record));

            bool printed;
            try
            {
                printed = await printer.Print(report);
            }
            finally
            {
                printer.Dispose();
            }

            Assert.False(printed);
        }

        private static int GetUnusedLoopbackPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
