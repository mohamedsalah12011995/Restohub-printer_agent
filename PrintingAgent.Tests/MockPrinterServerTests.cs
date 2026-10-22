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
    public sealed class MockPrinterServerTests
    {
        [Fact]
        public async Task CapturesRawBytesAndMetadataOnLoopbackOnly()
        {
            using var temp = new TempDirectory();
            using var server = new MockPrinterServer(new MockPrinterOptions
            {
                Port = 0,
                OutputDirectory = temp.Path
            });

            await server.StartAsync();

            Assert.Equal(IPAddress.Loopback, server.LocalEndPoint.Address);
            Assert.InRange(server.Port, 1, 65535);

            var expected = new byte[] { 0x1B, 0x40, 0x1D, 0x76, 0x30, 0x00, 0x0A };
            await SendAsync(server.Port, expected);

            var captures = await server.WaitForCaptureCountAsync(
                1,
                TimeSpan.FromSeconds(10));
            var capture = Assert.Single(captures);

            Assert.NotNull(capture.ConnectionId);
            Assert.Equal(expected.Length, capture.ByteCount);
            Assert.Equal(expected, File.ReadAllBytes(capture.CaptureFile));
            Assert.True(File.Exists(capture.MetadataFile));
            Assert.False(capture.PhysicalPrintConfirmed);
            Assert.Contains("does not prove", capture.PhysicalPrintNote);
            Assert.Equal("bytes-received", capture.TransportOutcome);
            Assert.Equal(
                IPAddress.Loopback.ToString(),
                capture.RemoteEndPoint.Split(':')[0]);

            var metadata = File.ReadAllText(capture.MetadataFile);
            Assert.Contains("\"PhysicalPrintConfirmed\": false", metadata);
            Assert.Contains("\"ByteCount\": " + expected.Length, metadata);
        }

        [Fact]
        public async Task AcceptsMultipleConnectionsAndWritesUniqueCaptureFiles()
        {
            using var temp = new TempDirectory();
            using var server = new MockPrinterServer(new MockPrinterOptions
            {
                Port = 0,
                OutputDirectory = temp.Path
            });
            await server.StartAsync();

            var first = new byte[] { 1, 2, 3 };
            var second = new byte[] { 4, 5, 6, 7 };

            await SendAsync(server.Port, first);
            await SendAsync(server.Port, second);

            var captures = await server.WaitForCaptureCountAsync(
                2,
                TimeSpan.FromSeconds(10));

            Assert.Equal(2, captures.Count);
            Assert.Equal(2, captures.Select(c => c.CaptureFile).Distinct().Count());
            Assert.Equal(2, captures.Select(c => c.MetadataFile).Distinct().Count());
            Assert.Contains(captures, c => c.ByteCount == first.Length);
            Assert.Contains(captures, c => c.ByteCount == second.Length);
            Assert.All(captures, c => Assert.False(c.PhysicalPrintConfirmed));
        }

        [Fact]
        public async Task DropAfterBytesClosesConnectionAndRecordsDroppedOutcome()
        {
            using var temp = new TempDirectory();
            using var server = new MockPrinterServer(new MockPrinterOptions
            {
                Port = 0,
                OutputDirectory = temp.Path,
                DropAfterBytes = 8
            });
            await server.StartAsync();

            var payload = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();

            try
            {
                await SendAsync(server.Port, payload);
            }
            catch (IOException)
            {
                // A reset is a valid client-side observation of this simulation.
            }
            catch (SocketException)
            {
            }

            var capture = Assert.Single(await server.WaitForCaptureCountAsync(
                1,
                TimeSpan.FromSeconds(10)));

            Assert.True(capture.Dropped);
            Assert.Equal("connection-dropped-by-mock", capture.TransportOutcome);
            Assert.InRange(capture.ByteCount, 8, payload.Length);
            Assert.Equal(capture.ByteCount, new FileInfo(capture.CaptureFile).Length);
            Assert.False(capture.PhysicalPrintConfirmed);
        }

        [Fact]
        public async Task CloseImmediatelySimulatesNoReadablePrintStream()
        {
            using var temp = new TempDirectory();
            using var server = new MockPrinterServer(new MockPrinterOptions
            {
                Port = 0,
                OutputDirectory = temp.Path,
                CloseImmediately = true
            });
            await server.StartAsync();

            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, server.Port);
            }

            var capture = Assert.Single(await server.WaitForCaptureCountAsync(
                1,
                TimeSpan.FromSeconds(10)));

            Assert.True(capture.ClosedImmediately);
            Assert.Equal("closed-immediately", capture.TransportOutcome);
            Assert.Equal(0, capture.ByteCount);
            Assert.False(capture.PhysicalPrintConfirmed);
        }

        [Fact]
        public async Task StopClosesTheLoopbackListenerAndIsIdempotent()
        {
            using var temp = new TempDirectory();
            using var server = new MockPrinterServer(new MockPrinterOptions
            {
                Port = 0,
                OutputDirectory = temp.Path
            });
            await server.StartAsync();
            var port = server.Port;

            await server.StopAsync();
            await server.StopAsync();

            using var client = new TcpClient();
            await Assert.ThrowsAnyAsync<Exception>(
                async () => await client.ConnectAsync(IPAddress.Loopback, port));
        }

        [Fact]
        public async Task AcceptDelayIsRecordedWithoutPretendingToBeAPrintConfirmation()
        {
            using var temp = new TempDirectory();
            using var server = new MockPrinterServer(new MockPrinterOptions
            {
                Port = 0,
                OutputDirectory = temp.Path,
                AcceptDelay = TimeSpan.FromMilliseconds(150)
            });
            await server.StartAsync();

            await SendAsync(server.Port, new byte[] { 9, 8, 7 });

            var capture = Assert.Single(await server.WaitForCaptureCountAsync(
                1,
                TimeSpan.FromSeconds(10)));

            Assert.True(capture.ApplicationAcceptDelayed);
            Assert.False(capture.PhysicalPrintConfirmed);
            Assert.Equal(3, capture.ByteCount);
        }

        private static async Task SendAsync(int port, byte[] bytes)
        {
            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port);
                using (var stream = client.GetStream())
                {
                    await stream.WriteAsync(bytes, 0, bytes.Length);
                    await stream.FlushAsync();
                }

                client.Close();
            }
        }
    }
}
