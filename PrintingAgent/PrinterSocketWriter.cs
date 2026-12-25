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
            CancellationToken ct, Action beforeFirstWrite,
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
                        beforeFirstWrite?.Invoke();
                        paperStarted = true;
                    }
                    await WriteBoundedAsync(stream, pages[i], timeout, ct, writeOverride)
                        .ConfigureAwait(false);
                    if (i < pages.Count - 1)
                        await WriteBoundedAsync(stream, new byte[] { 0x0A, 0x0A }, timeout, ct, writeOverride)
                            .ConfigureAwait(false);
                }
                await WriteBoundedAsync(stream, new byte[] { 0x1D, 0x56, 0x00 }, timeout, ct, writeOverride)
                    .ConfigureAwait(false);
                using (var flushTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    flushTimeout.CancelAfter(timeout);
                    await stream.FlushAsync(flushTimeout.Token).ConfigureAwait(false);
                }
                return NetworkPrintOutcome.Printed;
            }
            catch
            {
                return paperStarted
                    ? NetworkPrintOutcome.AmbiguousAfterPaper
                    : NetworkPrintOutcome.FailedBeforePaper;
            }
        }

        private static async Task WriteBoundedAsync(Stream stream, byte[] bytes,
            TimeSpan timeout, CancellationToken ct,
            Func<Stream, byte[], CancellationToken, Task> writeOverride)
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                linked.CancelAfter(timeout);
                if (writeOverride != null)
                    await writeOverride(stream, bytes, linked.Token).ConfigureAwait(false);
                else
                    await stream.WriteAsync(bytes, 0, bytes.Length, linked.Token).ConfigureAwait(false);
            }
        }
    }
}
