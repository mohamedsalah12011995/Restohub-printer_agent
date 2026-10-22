using System;

namespace PrintingAgent.Printing
{
    /// <summary>
    /// Retry delays for locally persisted jobs. Delays are based on the number of
    /// failed attempts (1-based) and are capped so a long outage does not produce
    /// an unbounded wait.
    /// </summary>
    public static class PrintRetryPolicy
    {
        private const double MaxPrintDelaySeconds = 300d;
        private const double MaxSyncDelaySeconds = 600d;
        private static readonly TimeSpan DegradedSyncDelay = TimeSpan.FromHours(1);

        public static TimeSpan GetPrintDelay(int failedAttempts)
        {
            var exponent = Math.Max(0, failedAttempts - 1);
            var seconds = Math.Min(MaxPrintDelaySeconds, 5d * Math.Pow(2d, exponent));
            return TimeSpan.FromSeconds(seconds);
        }

        public static TimeSpan GetSyncDelay(int failedAttempts)
        {
            var exponent = Math.Max(0, failedAttempts - 1);
            var seconds = Math.Min(MaxSyncDelaySeconds, 15d * Math.Pow(2d, exponent));
            return TimeSpan.FromSeconds(seconds);
        }

        /// <summary>
        /// After the fast status-sync budget is exhausted, keep trying at a low
        /// frequency so a long outage does not require manual intervention.
        /// </summary>
        public static TimeSpan GetDegradedSyncDelay()
        {
            return DegradedSyncDelay;
        }
    }
}
