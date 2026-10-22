using System;
using PrintingAgent.Printing;
using Xunit;

namespace PrintingAgent.Tests
{
    public sealed class RetryPolicyTests
    {
        [Theory]
        [InlineData(1, 5)]
        [InlineData(2, 10)]
        [InlineData(3, 20)]
        [InlineData(4, 40)]
        [InlineData(5, 80)]
        [InlineData(10, 300)]
        public void PrintDelay_GrowsAndIsCapped(int attempts, int expectedSeconds)
        {
            Assert.Equal(
                TimeSpan.FromSeconds(expectedSeconds),
                PrintRetryPolicy.GetPrintDelay(attempts));
        }

        [Theory]
        [InlineData(1, 15)]
        [InlineData(2, 30)]
        [InlineData(3, 60)]
        [InlineData(10, 600)]
        public void SyncDelay_GrowsAndIsCapped(int attempts, int expectedSeconds)
        {
            Assert.Equal(
                TimeSpan.FromSeconds(expectedSeconds),
                PrintRetryPolicy.GetSyncDelay(attempts));
        }
    }
}
