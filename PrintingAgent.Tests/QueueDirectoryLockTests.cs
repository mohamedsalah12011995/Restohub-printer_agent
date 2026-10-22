using PrintingAgent.Printing;
using Xunit;

namespace PrintingAgent.Tests
{
    public sealed class QueueDirectoryLockTests
    {
        [Fact]
        public void SecondAgentCannotAcquireTheSameQueueDirectory()
        {
            using var temp = new TempDirectory();

            Assert.True(QueueDirectoryLock.TryAcquire(temp.Path, out var first, out var firstError));
            Assert.Null(firstError);

            try
            {
                Assert.False(QueueDirectoryLock.TryAcquire(temp.Path, out var second, out var secondError));
                Assert.Null(second);
                Assert.False(string.IsNullOrWhiteSpace(secondError));
                Assert.Contains("Another PrintingAgent instance", secondError);
            }
            finally
            {
                first.Dispose();
            }

            Assert.True(QueueDirectoryLock.TryAcquire(temp.Path, out var third, out _));
            third.Dispose();
        }
    }
}
