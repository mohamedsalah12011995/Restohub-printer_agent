using System.Threading.Channels;
using Xunit;

namespace PrintingAgent.Tests
{
    public sealed class PrintEventIntakeTests
    {
        [Fact]
        public void TryEnqueue_AcceptsValidOrderAndPreservesIntakeDefaults()
        {
            var channel = Channel.CreateUnbounded<(
                int orderId,
                int times,
                bool retryFailedOnly,
                string documentKey)>();

            var accepted = PrintEventIntake.TryEnqueue(channel.Writer, 123, out var error);

            Assert.True(accepted);
            Assert.Null(error);
            Assert.True(channel.Reader.TryRead(out var request));
            Assert.Equal(123, request.orderId);
            Assert.Equal(1, request.times);
            Assert.False(request.retryFailedOnly);
            Assert.Null(request.documentKey);
        }

        [Fact]
        public void TryEnqueue_RejectsInvalidOrderIdAndUnavailableChannel()
        {
            var channel = Channel.CreateUnbounded<(
                int orderId,
                int times,
                bool retryFailedOnly,
                string documentKey)>();

            Assert.False(PrintEventIntake.TryEnqueue(channel.Writer, 0, out var invalidError));
            Assert.Contains("invalid", invalidError);

            Assert.False(PrintEventIntake.TryEnqueue(null, 123, out var missingError));
            Assert.Contains("unavailable", missingError);
        }
    }
}
