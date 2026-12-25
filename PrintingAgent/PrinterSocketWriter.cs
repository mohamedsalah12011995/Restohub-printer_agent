using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PrintingAgent
{
    public enum NetworkPrintOutcome { Printed, FailedBeforePaper, AmbiguousAfterPaper }

    /// <summary>
    /// Bounded printer writes. The paper-started marker is invoked immediately
    /// before the first write; any timeout/cancellation/failure after that is
    /// Ambiguous, never a retryable Failed.
    /// </summary>
    public static class PrinterSocketWriter
    {
        public static async Task<NetworkPrintOutcome> WritePagesAsync(
            Stream stream, IList<byte[]> pages, TimeSpan timeout,
            CancellationToken ct, Func<Task> beforeFirstWrite,
            Func<Stream, byte[], CancellationToken, Task> writeOverride = null)
        {
            if (pages == null || pages.Count == 0 || pages.All(p => p == null || p.Length == 0))
                return NetworkPrintOutcome.FailedBeforePaper;
            var paperStarted = false;
            try
            {
                for (int i = 0; i < pages.Count; i++)
                {
                    if (!paperStarted)
                    {
                        // Mark before awaiting: if marker/ACK throws, no
                        // byte was written but result must not be retryable
                        // Failed until operator/server fencing resolves it.
                        paperStarted = true;
                        if (beforeFirstWrite != null)
                            await beforeFirstWrite().ConfigureAwait(false);
                    }
                    await WriteBoundedAsync(stream, pages[i], timeout, ct, writeOverride)
                        .ConfigureAwait(false);
                    if (i < pages.Count - 1)
                        await WriteBoundedAsync(stream, new byte[] { 0x0A, 0x0A }, timeout, ct, writeOverride)
                            .ConfigureAwait(false);
                }
                await WriteBoundedAsync(stream, new byte[] { 0x1D, 0x56, 0x00 }, timeout, ct, writeOverride)
                    .ConfigureAwait(false);
                await BoundedAsync(stream, token => stream.FlushAsync(token), timeout, ct)
                    .ConfigureAwait(false);
                return NetworkPrintOutcome.Printed;
            }
            catch
            {
                return paperStarted
                    ? NetworkPrintOutcome.AmbiguousAfterPaper
                    : NetworkPrintOutcome.FailedBeforePaper;
            }
        }

        private static Task WriteBoundedAsync(Stream stream, byte[] bytes,
            TimeSpan timeout, CancellationToken ct,
            Func<Stream, byte[], CancellationToken, Task> writeOverride) =>
            BoundedAsync(stream, token => writeOverride != null
                ? writeOverride(stream, bytes, token)
                : stream.WriteAsync(bytes, 0, bytes.Length, token), timeout, ct);

        private static async Task BoundedAsync(Stream stream,
            Func<CancellationToken, Task> operation, TimeSpan timeout, CancellationToken ct)
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                linked.CancelAfter(timeout);
                var task = operation(linked.Token);
                // Do not rely on NetworkStream.WriteAsync honoring the token
                // mid-write on net48. Race it, then close the stream/socket
                // so a hung write is torn down and the print gate is freed.
                var completed = await Task.WhenAny(task,
                    Task.Delay(Timeout.Infinite, linked.Token)).ConfigureAwait(false);
                if (completed != task)
                {
                    try { stream.Dispose(); } catch { }
                    throw new TimeoutException("Printer socket operation timed out.");
                }
                await task.ConfigureAwait(false);
            }
        }
    }
}
