using System;

namespace PrintingAgent
{
    public static class AuthFailure
    {
        public static bool IsUnauthorized(Exception exception)
        {
            for (var current = exception; current != null; current = current.InnerException)
            {
                var message = current.Message ?? string.Empty;
                if (message.IndexOf("401", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    message.IndexOf("unauthorized", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }
    }
}
