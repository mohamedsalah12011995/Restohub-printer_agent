using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace PrintingAgent.Tests
{
    public sealed class HttpHelperTests
    {
        [Fact]
        public async Task GetBytes_UsesWildcardAcceptHeaderAndReturnsBytes()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var acceptTask = listener.AcceptTcpClientAsync();
                var downloadTask = HttpHelper.GetBytes(
                    $"http://127.0.0.1:{port}/logo");

                using var client = await acceptTask;
                using var stream = client.GetStream();

                var requestHeaders = await ReadHeadersAsync(stream);
                Assert.Contains(
                    "Accept: */*",
                    requestHeaders,
                    StringComparison.OrdinalIgnoreCase);

                var body = new byte[] { 1, 2, 3, 4 };
                var responseHeaders = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: image/png\r\n" +
                    $"Content-Length: {body.Length}\r\n" +
                    "Connection: close\r\n\r\n");

                await stream.WriteAsync(responseHeaders, 0, responseHeaders.Length);
                await stream.WriteAsync(body, 0, body.Length);
                await stream.FlushAsync();

                Assert.Equal(body, await downloadTask);
            }
            finally
            {
                listener.Stop();
            }
        }

        [Fact]
        public async Task GetBytes_NonSuccessStatus_ThrowsSoLogoFallbackCanRun()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var acceptTask = listener.AcceptTcpClientAsync();
                var downloadTask = HttpHelper.GetBytes(
                    $"http://127.0.0.1:{port}/logo");

                using var client = await acceptTask;
                using var stream = client.GetStream();
                await ReadHeadersAsync(stream);

                var response = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 503 Service Unavailable\r\n" +
                    "Content-Length: 0\r\n" +
                    "Connection: close\r\n\r\n");

                await stream.WriteAsync(response, 0, response.Length);
                await stream.FlushAsync();

                await Assert.ThrowsAsync<Exception>(() => downloadTask);
            }
            finally
            {
                listener.Stop();
            }
        }

        private static async Task<string> ReadHeadersAsync(NetworkStream stream)
        {
            using var reader = new StreamReader(
                stream,
                Encoding.ASCII,
                detectEncodingFromByteOrderMarks: false,
                bufferSize: 1024,
                leaveOpen: true);

            var headers = new StringBuilder();
            string line;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                headers.AppendLine(line);

            return headers.ToString();
        }
    }
}
