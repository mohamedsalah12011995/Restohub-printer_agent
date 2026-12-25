using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace PrintingAgent
{
    /// <summary>
    /// Real TCP printer path, separated from RDLC/WinForms so the harness can
    /// compile and exercise marker-before-first-byte and socket teardown.
    /// </summary>
    public static class TcpPrinterTransport
    {
        public static async Task<NetworkPrintOutcome> SendAsync(string ip, int port,
            IList<byte[]> pages, TimeSpan timeout, CancellationToken ct,
            Func<Task> beforeFirstWrite, TimeSpan? connectTimeout = null)
        {
            var paperStarted = false;
            try
            {
                // The print connection itself is the reachability probe;
                // a separate probe connection can wedge simple printers.
                using (var client = new TcpClient())
                {
                    client.SendTimeout = (int)Math.Max(1000, timeout.TotalMilliseconds);
                    var connected = await ConnectBoundedAsync(
                        () => client.ConnectAsync(ip, port),
                        connectTimeout ?? timeout, ct,
                        () => { try { client.Close(); } catch { } })
                        .ConfigureAwait(false);
                    if (!connected || !client.Connected)
                        return NetworkPrintOutcome.FailedBeforePaper;
                    using (var stream = client.GetStream())
                    {
                        stream.WriteTimeout = client.SendTimeout;
                        return await PrinterSocketWriter.WritePagesAsync(
                            stream, pages, timeout, ct, async () =>
                            {
                                paperStarted = true;
                                if (beforeFirstWrite != null)
                                    await beforeFirstWrite().ConfigureAwait(false);
                            }).ConfigureAwait(false);
                    }
                }
            }
            catch
            {
                return paperStarted
                    ? NetworkPrintOutcome.AmbiguousAfterPaper
                    : NetworkPrintOutcome.FailedBeforePaper;
            }
        }

        public static async Task<bool> ConnectBoundedAsync(Func<Task> connect,
            TimeSpan connectTimeout, CancellationToken ct, Action close)
        {
            var task = connect();
            var completed = await Task.WhenAny(task, Task.Delay(connectTimeout, ct))
                .ConfigureAwait(false);
            if (completed != task)
            {
                close?.Invoke();
                return false;
            }
            await task.ConfigureAwait(false);
            return true;
        }

        /// <summary>TCP reachability probe only; it does not prove paper state.</summary>
        public static async Task<bool> ProbeAsync(string ip, int port)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var connect = client.ConnectAsync(ip, port);
                    var completed = await Task.WhenAny(connect, Task.Delay(2000))
                        .ConfigureAwait(false);
                    if (completed != connect) try { client.Close(); } catch { }
                    return completed == connect && client.Connected;
                }
            }
            catch { return false; }
        }
    }
}
