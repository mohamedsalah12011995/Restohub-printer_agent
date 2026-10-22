using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace PrintingAgent.MockPrinter
{
    /// <summary>
    /// Test-only TCP endpoint that accepts the agent's raw ESC/POS connection and
    /// writes every received byte stream to a uniquely named capture file.
    ///
    /// It binds to 127.0.0.1 only. It does not emulate a printer, does not send an
    /// acknowledgement, and cannot prove that a physical printer produced output.
    /// </summary>
    public sealed class MockPrinterServer : IDisposable
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private const string PhysicalPrintNote =
            "TCP bytes were captured. This does not prove that a physical printer printed the document.";

        private readonly object _gate = new object();
        private readonly List<MockPrinterCapture> _captures = new List<MockPrinterCapture>();
        private readonly ConcurrentDictionary<long, TcpClient> _clients =
            new ConcurrentDictionary<long, TcpClient>();
        private readonly ConcurrentDictionary<long, Task> _handlers =
            new ConcurrentDictionary<long, Task>();

        private readonly MockPrinterOptions _options;
        private readonly string _outputDirectory;
        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private Task _acceptTask;
        private long _nextConnectionId;
        private bool _started;
        private bool _disposed;

        public MockPrinterServer(MockPrinterOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _options.Validate();
            _outputDirectory = Path.GetFullPath(_options.OutputDirectory);
        }

        /// <summary>
        /// Actual port selected by the operating system when Port was 0.
        /// </summary>
        public int Port { get; private set; }

        public IPEndPoint LocalEndPoint { get; private set; }

        public string OutputDirectory => _outputDirectory;

        public string LastError { get; private set; }

        public int CaptureCount
        {
            get
            {
                lock (_gate)
                {
                    return _captures.Count;
                }
            }
        }

        public IReadOnlyList<MockPrinterCapture> Captures
        {
            get
            {
                lock (_gate)
                {
                    return _captures.ToList();
                }
            }
        }

        public Task StartAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(MockPrinterServer));

            if (_started)
                throw new InvalidOperationException("The mock printer has already been started.");

            _started = true;
            Directory.CreateDirectory(_outputDirectory);

            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _listener = new TcpListener(IPAddress.Loopback, _options.Port);
            _listener.Start(50);

            LocalEndPoint = (IPEndPoint)_listener.LocalEndpoint;
            Port = LocalEndPoint.Port;

            _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
            return Task.CompletedTask;
        }

        public async Task StopAsync()
        {
            var listener = _listener;
            if (listener == null)
                return;

            _listener = null;

            try
            {
                _cts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                listener.Stop();
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }

            foreach (var client in _clients.Values)
            {
                try
                {
                    client.Close();
                }
                catch
                {
                    // Best-effort shutdown of a test connection.
                }
            }

            var acceptTask = _acceptTask;
            if (acceptTask != null)
            {
                try
                {
                    await acceptTask.ConfigureAwait(false);
                }
                catch
                {
                    // The accept loop is expected to stop with a socket exception.
                }
            }

            var handlers = _handlers.Values.ToArray();
            if (handlers.Length > 0)
            {
                try
                {
                    await Task.WhenAll(handlers).ConfigureAwait(false);
                }
                catch
                {
                    // Each handler records its own failure in the capture metadata.
                }
            }

            try
            {
                _cts?.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }

            _cts = null;
            _acceptTask = null;
        }

        private async Task AcceptLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException ex)
                {
                    if (!cancellationToken.IsCancellationRequested)
                        LastError = ex.Message;
                    break;
                }
                catch (Exception ex)
                {
                    if (!cancellationToken.IsCancellationRequested)
                        LastError = ex.GetType().Name + ": " + ex.Message;
                    break;
                }

                var connectionId = Interlocked.Increment(ref _nextConnectionId);
                _clients[connectionId] = client;

                var task = Task.Run(() => HandleClientAsync(connectionId, client, cancellationToken));
                _handlers[connectionId] = task;
            }
        }

        private async Task HandleClientAsync(
            long connectionId,
            TcpClient client,
            CancellationToken cancellationToken)
        {
            var connectedAt = DateTimeOffset.UtcNow;
            var correlationId = Guid.NewGuid().ToString("N");
            var fileNameBase = "capture-" + connectedAt.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'") +
                               "-" + correlationId;
            var capturePath = Path.Combine(_outputDirectory, fileNameBase + ".bin");
            var metadataPath = Path.Combine(_outputDirectory, fileNameBase + ".metadata.json");

            var capture = new MockPrinterCapture
            {
                ConnectionId = correlationId,
                ConnectedAtUtc = connectedAt,
                RemoteEndPoint = TryGetRemoteEndPoint(client),
                CaptureFile = capturePath,
                MetadataFile = metadataPath,
                ApplicationAcceptDelayed = _options.AcceptDelay > TimeSpan.Zero,
                TransportOutcome = "connection-open",
                PhysicalPrintConfirmed = false,
                PhysicalPrintNote = PhysicalPrintNote
            };

            var byteCount = 0;
            try
            {
                using (client)
                using (var stream = client.GetStream())
                using (var captureStream = new FileStream(
                    capturePath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.Read))
                {
                    if (_options.CloseImmediately)
                    {
                        capture.ClosedImmediately = true;
                        capture.TransportOutcome = "closed-immediately";
                        CloseWithReset(client);
                        return;
                    }

                    if (_options.AcceptDelay > TimeSpan.Zero)
                    {
                        await Task.Delay(_options.AcceptDelay, cancellationToken).ConfigureAwait(false);
                    }

                    var buffer = new byte[_options.ReceiveBufferSize];
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        var read = await stream.ReadAsync(
                            buffer,
                            0,
                            buffer.Length,
                            cancellationToken).ConfigureAwait(false);

                        if (read == 0)
                            break;

                        await captureStream.WriteAsync(buffer, 0, read, cancellationToken)
                            .ConfigureAwait(false);
                        byteCount += read;

                        if (_options.DropAfterBytes.HasValue &&
                            byteCount >= _options.DropAfterBytes.Value)
                        {
                            capture.Dropped = true;
                            capture.TransportOutcome = "connection-dropped-by-mock";
                            CloseWithReset(client);
                            break;
                        }
                    }

                    if (!capture.Dropped && !capture.ClosedImmediately)
                    {
                        capture.TransportOutcome = byteCount == 0
                            ? "empty-connection"
                            : "bytes-received";
                    }

                    try
                    {
                        captureStream.Flush(true);
                    }
                    catch (Exception ex)
                    {
                        capture.ReadError = "Capture flush failed: " + ex.Message;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                capture.TransportOutcome = "server-stopped";
            }
            catch (Exception ex)
            {
                capture.ReadError = ex.GetType().Name + ": " + ex.Message;
                if (capture.TransportOutcome == "connection-open")
                    capture.TransportOutcome = "read-error";
            }
            finally
            {
                capture.ByteCount = byteCount;
                capture.DisconnectedAtUtc = DateTimeOffset.UtcNow;

                try
                {
                    client.Close();
                }
                catch
                {
                }

                try
                {
                    WriteMetadata(capture);
                }
                catch (Exception ex)
                {
                    LastError = "Could not write capture metadata: " + ex.Message;
                }

                TcpClient ignored;
                _clients.TryRemove(connectionId, out ignored);

                lock (_gate)
                {
                    _captures.Add(capture);
                }
            }
        }

        private void WriteMetadata(MockPrinterCapture capture)
        {
            Directory.CreateDirectory(_outputDirectory);
            var json = JsonConvert.SerializeObject(capture, Formatting.Indented);
            File.WriteAllText(capture.MetadataFile, json, Utf8NoBom);
        }

        private static void CloseWithReset(TcpClient client)
        {
            try
            {
                client.Client.LingerState = new LingerOption(true, 0);
            }
            catch
            {
            }

            client.Close();
        }

        private static string TryGetRemoteEndPoint(TcpClient client)
        {
            try
            {
                return client.Client.RemoteEndPoint?.ToString();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Waits until at least <paramref name="count"/> connections have finished
        /// and their capture metadata is available.
        /// </summary>
        public async Task<IReadOnlyList<MockPrinterCapture>> WaitForCaptureCountAsync(
            int count,
            TimeSpan timeout,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (count < 0)
                throw new ArgumentOutOfRangeException(nameof(count));

            var deadline = DateTime.UtcNow + timeout;
            while (true)
            {
                var captures = Captures;
                if (captures.Count >= count)
                    return captures;

                if (DateTime.UtcNow >= deadline)
                    throw new TimeoutException(
                        "Timed out waiting for " + count + " mock-printer connection(s); observed " +
                        captures.Count + ".");

                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            try
            {
                StopAsync().GetAwaiter().GetResult();
            }
            catch
            {
                // Disposal is best effort in the test harness.
            }
        }
    }
}
