using System;

namespace PrintingAgent
{
    public static class RetryPolicy
    {
        public const int MaxAttempts = 5;

        public static bool ShouldRetry(int attempt)
        {
            return attempt >= 1 && attempt < MaxAttempts;
        }

        public static TimeSpan DelayForAttempt(int attempt)
        {
            switch (attempt)
            {
                case 1: return TimeSpan.FromSeconds(5);
                case 2: return TimeSpan.FromSeconds(15);
                case 3: return TimeSpan.FromSeconds(30);
                default: return TimeSpan.FromSeconds(60);
            }
        }
    }
}
