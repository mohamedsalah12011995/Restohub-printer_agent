using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.SignalR.Protocol;

namespace PrintingAgent.Tests
{
    /// <summary>
    /// A small in-process SignalR transport. It speaks the real SignalR JSON
    /// handshake and invocation protocol without requiring a separate server process.
    /// </summary>
    internal sealed class InMemoryHubConnectionFactory : IConnectionFactory, IDisposable
    {
        private readonly JsonHubProtocol _protocol = new JsonHubProtocol();
        private readonly object _gate = new object();
        private readonly List<InMemoryHubPeer> _peers = new List<InMemoryHubPeer>();

        public InMemoryHubPeer LatestPeer
        {
            get
            {
                lock (_gate)
                {
                    return _peers.Count == 0 ? null : _peers[_peers.Count - 1];
                }
            }
        }

        public ValueTask<ConnectionContext> ConnectAsync(
            EndPoint endpoint,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var toClient = new Pipe();
            var fromClient = new Pipe();
            var peer = new InMemoryHubPeer(toClient.Writer, fromClient.Reader, _protocol);
            var transport = new DuplexPipe(toClient.Reader, fromClient.Writer);
            var context = new DefaultConnectionContext(
                Guid.NewGuid().ToString("N"),
                transport,
                new DuplexPipe(fromClient.Reader, toClient.Writer));

            lock (_gate)
            {
                _peers.Add(peer);
            }

            _ = peer.RunAsync();
            return new ValueTask<ConnectionContext>(context);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                foreach (var peer in _peers)
                    peer.Close();
            }
        }
    }

    internal sealed class InMemoryHubPeer
    {
        private readonly PipeWriter _toClient;
        private readonly PipeReader _fromClient;
        private readonly JsonHubProtocol _protocol;
        private readonly Channel<HubMessage> _outgoing =
            Channel.CreateUnbounded<HubMessage>();

        public InMemoryHubPeer(
            PipeWriter toClient,
            PipeReader fromClient,
            JsonHubProtocol protocol)
        {
            _toClient = toClient;
            _fromClient = fromClient;
            _protocol = protocol;
        }

        public Exception Failure { get; private set; }

        public void Send(string target, params object[] arguments)
        {
            _outgoing.Writer.TryWrite(
                new InvocationMessage(null, target, arguments));
        }

        public void Close()
        {
            _outgoing.Writer.TryComplete();

            try
            {
                _toClient.Complete(new IOException("The test SignalR connection was closed."));
            }
            catch
            {
                // The client may already have completed the pipe.
            }

            try
            {
                _fromClient.CancelPendingRead();
            }
            catch
            {
                // The client may already have completed the pipe.
            }
        }

        public async Task RunAsync()
        {
            try
            {
                await ReadHandshakeAsync().ConfigureAwait(false);
                await WriteHandshakeResponseAsync().ConfigureAwait(false);

                var readTask = ReadClientMessagesAsync();
                await WriteServerMessagesAsync().ConfigureAwait(false);
                await readTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected when the test closes the connection.
            }
            catch (Exception ex)
            {
                Failure = ex;
            }
        }

        private async Task ReadHandshakeAsync()
        {
            while (true)
            {
                var result = await _fromClient.ReadAsync().ConfigureAwait(false);
                var buffer = result.Buffer;
                var delimiter = buffer.PositionOf((byte)0x1e);

                if (delimiter != null)
                {
                    _fromClient.AdvanceTo(buffer.GetPosition(1, delimiter.Value));
                    return;
                }

                _fromClient.AdvanceTo(buffer.Start, buffer.End);

                if (result.IsCompleted)
                    throw new IOException("The client closed before completing the SignalR handshake.");
            }
        }

        private async Task WriteHandshakeResponseAsync()
        {
            var response = Encoding.UTF8.GetBytes(
                "{\"protocol\":\"json\",\"version\":1}\u001e");

            await _toClient.WriteAsync(response).ConfigureAwait(false);
            await _toClient.FlushAsync().ConfigureAwait(false);
        }

        private async Task ReadClientMessagesAsync()
        {
            while (true)
            {
                var result = await _fromClient.ReadAsync().ConfigureAwait(false);
                if (result.IsCompleted)
                    return;

                // The test does not need client invocations. Consuming them keeps
                // the client's output pipe from filling up.
                _fromClient.AdvanceTo(result.Buffer.End);
            }
        }

        private async Task WriteServerMessagesAsync()
        {
            while (await _outgoing.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (_outgoing.Reader.TryRead(out var message))
                {
                    _protocol.WriteMessage(message, _toClient);
                    await _toClient.FlushAsync().ConfigureAwait(false);
                }
            }
        }
    }

    internal sealed class DuplexPipe : IDuplexPipe
    {
        public DuplexPipe(PipeReader input, PipeWriter output)
        {
            Input = input;
            Output = output;
        }

        public PipeReader Input { get; }

        public PipeWriter Output { get; }
    }
}
