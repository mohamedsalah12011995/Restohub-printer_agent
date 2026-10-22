using System;

namespace PrintingAgent.Printing
{
    /// <summary>
    /// Raised when the printer transport failed after it had begun writing bytes.
    /// The receipt may or may not have printed, so the record must be treated as
    /// ambiguous rather than automatically retried.
    /// </summary>
    public sealed class PrintOutcomeUnknownException : Exception
    {
        public PrintOutcomeUnknownException(string message)
            : base(message)
        {
        }

        public PrintOutcomeUnknownException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
