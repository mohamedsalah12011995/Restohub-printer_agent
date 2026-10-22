using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace PrintingAgent.Tests
{
    public sealed class SignalRContractTests
    {
        [Fact]
        public async Task TwoArgumentPrintInvocation_DispatchesOrderIdAndPayload()
        {
            using var server = new InMemoryHubConnectionFactory();
            await using var connection = CreateConnection(server);

            var received = new TaskCompletionSource<(int OrderId, object Payload)>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            using var subscription = PrintEventContract.Register(
                connection,
                (orderId, payload) => received.TrySetResult((orderId, payload)));

            await connection.StartAsync();

            server.LatestPeer.Send("Print", 42, new { Value = "receipt" });

            var result = await WaitAsync(received.Task);

            Assert.Equal(42, result.OrderId);
            Assert.NotNull(result.Payload);
        }

        [Fact]
        public async Task TwoArgumentPrintInvocation_AllowsNullInlinePayload()
        {
            using var server = new InMemoryHubConnectionFactory();
            await using var connection = CreateConnection(server);

            var received = new TaskCompletionSource<(int OrderId, object Payload)>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            using var subscription = PrintEventContract.Register(
                connection,
                (orderId, payload) => received.TrySetResult((orderId, payload)));

            await connection.StartAsync();

            server.LatestPeer.Send("Print", 43, null);

            var result = await WaitAsync(received.Task);

            Assert.Equal(43, result.OrderId);
            Assert.Null(result.Payload);
        }

        [Fact]
        public async Task OneArgumentPrintInvocation_DoesNotInvokeTwoArgumentHandler()
        {
            using var server = new InMemoryHubConnectionFactory();
            await using var connection = CreateConnection(server);

            var invoked = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            using var subscription = PrintEventContract.Register(
                connection,
                (orderId, payload) => invoked.TrySetResult(true));

            await connection.StartAsync();

            server.LatestPeer.Send("Print", 44);
            await Task.Delay(300);

            Assert.False(invoked.Task.IsCompleted);
        }

        [Fact]
        public async Task OneArgumentPrintInvocation_IsReportedBySignalRLogging()
        {
            var messages = new List<string>();
            using var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.SetMinimumLevel(LogLevel.Warning);
                builder.AddProvider(new SignalRLoggerProvider(
                    (level, category, message) =>
                        messages.Add($"{level}|{category}|{message}")));
            });

            using var server = new InMemoryHubConnectionFactory();
            await using var connection = CreateConnection(
                server,
                loggerFactory: loggerFactory);

            using var subscription = PrintEventContract.Register(
                connection,
                (orderId, payload) => { });

            await connection.StartAsync();
            server.LatestPeer.Send("Print", 44);
            await Task.Delay(300);

            Assert.Contains(
                messages,
                value => value.IndexOf("bind", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         value.IndexOf("argument", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        [Fact]
        public async Task RegisteredPrintHandler_ReceivesEventsAfterReconnect()
        {
            using var server = new InMemoryHubConnectionFactory();
            await using var connection = CreateConnection(
                server,
                new ImmediateRetryPolicy(maxRetries: 3));

            var reconnected = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            connection.Reconnected += _ =>
            {
                reconnected.TrySetResult(true);
                return Task.CompletedTask;
            };

            var received = new TaskCompletionSource<int>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = PrintEventContract.Register(
                connection,
                (orderId, payload) => received.TrySetResult(orderId));

            await connection.StartAsync();
            var firstPeer = server.LatestPeer;
            Assert.NotNull(firstPeer);

            firstPeer.Close();

            await WaitAsync(reconnected.Task);
            var secondPeer = server.LatestPeer;
            Assert.NotNull(secondPeer);
            Assert.NotSame(firstPeer, secondPeer);

            secondPeer.Send("Print", 45, null);
            var orderId = await WaitAsync(received.Task);

            Assert.Equal(45, orderId);
        }

        [Fact]
        public async Task PrintEventContract_RejectsNullArguments()
        {
            Assert.Throws<ArgumentNullException>(
                () => PrintEventContract.Register(null, (_, __) => { }));

            using var server = new InMemoryHubConnectionFactory();
            await using var connection = CreateConnection(server);
            Assert.Throws<ArgumentNullException>(
                () => PrintEventContract.Register(connection, null));
        }

        private static HubConnection CreateConnection(
            InMemoryHubConnectionFactory server,
            IRetryPolicy retryPolicy = null,
            ILoggerFactory loggerFactory = null)
        {
            var services = new ServiceCollection().BuildServiceProvider();
            var endpoint = new IPEndPoint(IPAddress.Loopback, 0);
            var logger = loggerFactory ?? NullLoggerFactory.Instance;

            if (retryPolicy == null)
            {
                return new HubConnection(
                    server,
                    new JsonHubProtocol(),
                    endpoint,
                    services,
                    logger);
            }

            return new HubConnection(
                server,
                new JsonHubProtocol(),
                endpoint,
                services,
                logger,
                retryPolicy);
        }

        private static async Task<T> WaitAsync<T>(Task<T> task, int timeoutMs = 5000)
        {
            var completed = await Task.WhenAny(task, Task.Delay(timeoutMs));
            Assert.Same(task, completed);
            return await task;
        }

        private sealed class ImmediateRetryPolicy : IRetryPolicy
        {
            private readonly int _maxRetries;

            public ImmediateRetryPolicy(int maxRetries)
            {
                _maxRetries = maxRetries;
            }

            public TimeSpan? NextRetryDelay(RetryContext retryContext)
            {
                return retryContext.PreviousRetryCount < _maxRetries
                    ? TimeSpan.Zero
                    : (TimeSpan?)null;
            }
        }
    }
}
