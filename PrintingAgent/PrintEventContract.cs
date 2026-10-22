using System;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR.Client;

namespace PrintingAgent
{
    /// <summary>
    /// The backend sends Print with the order id and an optional inline OrderRDLC.
    /// Keeping the registration in one place makes the wire contract testable.
    /// </summary>
    internal static class PrintEventContract
    {
        public const string MethodName = "Print";

        public static IDisposable Register(
            HubConnection connection,
            Action<int, object> onPrint)
        {
            if (connection == null)
                throw new ArgumentNullException(nameof(connection));

            if (onPrint == null)
                throw new ArgumentNullException(nameof(onPrint));

            return connection.On<int, object>(MethodName, onPrint);
        }
    }

    /// <summary>
    /// Converts a received Print event into the existing in-memory intake request.
    /// Durable acceptance still happens later, after the canonical payload is fetched.
    /// </summary>
    internal static class PrintEventIntake
    {
        public static bool TryEnqueue(
            ChannelWriter<(int orderId, int times, bool retryFailedOnly, string documentKey)> writer,
            int orderId,
            out string error)
        {
            if (writer == null)
            {
                error = "print intake channel is unavailable";
                return false;
            }

            if (orderId <= 0)
            {
                error = $"order id {orderId} is invalid";
                return false;
            }

            if (!writer.TryWrite((orderId, 1, false, null)))
            {
                error = "print intake channel rejected the event";
                return false;
            }

            error = null;
            return true;
        }
    }
}
