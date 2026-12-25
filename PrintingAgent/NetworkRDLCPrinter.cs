using Microsoft.Reporting.WebForms;
using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PrintingAgent
{
    public enum NetworkPrintOutcome { Printed, FailedBeforePaper, AmbiguousAfterPaper }

    public class NetworkRDLCPrinter : IDisposable
    {
        private int m_currentPageIndex;
        private List<Stream> m_streams;
        private LocalReport m_report;
        private string m_printerIP;
        private int m_printerPort;
        string deviceInfo;
        /// <summary>
        /// Initialize RDLC Printer for Network Printer
        /// </summary>
        /// <param name="printerIP">Printer IP address (e.g., "192.168.1.13")</param>
        /// <param name="printerPort">Printer port (typically 9100 for ESC/POS printers)</param>
        public NetworkRDLCPrinter(string printerIP, int printerPort = 9100, string deviceInfo = null)
        {
            m_printerIP = printerIP;
            m_printerPort = printerPort;
            this.deviceInfo = deviceInfo;
        }

        /// <summary>
        /// Print RDLC report directly to network printer
        /// </summary>
        public async Task<bool> Print(LocalReport report) =>
            await PrintAsync(report, CancellationToken.None, null) == NetworkPrintOutcome.Printed;

        public async Task<NetworkPrintOutcome> PrintAsync(LocalReport report,
            CancellationToken ct, Action beforeFirstWrite)
        {
            m_report = report;
            RenderReportToImages();
            // Convert every page before connecting: rendering/conversion
            // failures are still safely Failed because no byte was written.
            var pages = new List<byte[]>();
            for (int i = 0; i < m_streams.Count; i++)
                pages.Add(ConvertEmfToPrintData(m_streams[i]));
            return await SendToNetworkPrinter(pages, ct, beforeFirstWrite);
        }

        private void RenderReportToImages()
        {
            // Device info for 80mm thermal receipt printer
            //string deviceInfo = @"
            //<DeviceInfo>
            //    <OutputFormat>EMF</OutputFormat>
            //    <PageWidth>3.15in</PageWidth>
            //    <PageHeight>7in</PageHeight>
            //    <MarginTop>0.0in</MarginTop>
            //    <MarginBottom>0.0in</MarginBottom>
            //    <MarginLeft>0.0in</MarginLeft>
            //    <MarginRight>0.0in</MarginRight>
            //</DeviceInfo>";

            Warning[] warnings;
            m_streams = new List<Stream>();

            // Render the report as EMF images
            m_report.Render("Image", deviceInfo, CreateStream, out warnings);

            // Reset stream positions
            foreach (Stream stream in m_streams)
            {
                stream.Position = 0;
            }
        }

        private Stream CreateStream(string name, string fileNameExtension,
                                     Encoding encoding, string mimeType, bool willSeek)
        {
            Stream stream = new MemoryStream();
            m_streams.Add(stream);
            return stream;
        }

        private async Task<NetworkPrintOutcome> SendToNetworkPrinter(
            List<byte[]> pages, CancellationToken ct, Action beforeFirstWrite)
        {
            var paperStarted = false;
            try
            {
                if (!await IsPrinterActiveAsync(m_printerIP, m_printerPort))
                    return NetworkPrintOutcome.FailedBeforePaper;
                using (TcpClient client = new TcpClient())
                {
                    await client.ConnectAsync(m_printerIP, m_printerPort);
                    using (NetworkStream stream = client.GetStream())
                    {
                        for (int pageIndex = 0; pageIndex < pages.Count; pageIndex++)
                        {
                            if (!paperStarted)
                            {
                                // Durable marker must flush before first byte.
                                beforeFirstWrite?.Invoke();
                                paperStarted = true;
                            }
                            await stream.WriteAsync(pages[pageIndex], 0, pages[pageIndex].Length, ct);
                            if (pageIndex < pages.Count - 1)
                                await stream.WriteAsync(new byte[] { 0x0A, 0x0A }, 0, 2, ct);
                        }
                        if (!paperStarted)
                        {
                            beforeFirstWrite?.Invoke();
                            paperStarted = true;
                        }
                        await stream.WriteAsync(new byte[] { 0x1D, 0x56, 0x00 }, 0, 3, ct);
                        await stream.FlushAsync(ct);
                    }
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


        /// <summary>TCP reachability probe only; it does not prove paper state.</summary>
        public static Task<bool> ProbeAsync(string ip, int port) =>
            new NetworkRDLCPrinter(ip, port).IsPrinterActiveAsync(ip, port);

        private async Task<bool> IsPrinterActiveAsync(string ip, int port)
        {
            try
            {
                using var client = new TcpClient();

                var connectTask = client.ConnectAsync(ip, port);

                var timeoutTask = Task.Delay(2000);

                var completed = await Task.WhenAny(connectTask, timeoutTask);

                return completed == connectTask && client.Connected;
            }
            catch
            {
                return false;
            }
        }

        private byte[] ConvertEmfToPrintData(Stream emfStream)
        {
            // For ESC/POS thermal printers, we need to convert EMF to a printable format
            // This method uses the PrintDocument approach to render EMF to printer graphics

            using (MemoryStream printStream = new MemoryStream())
            {
                // Create a temporary PrintDocument to render the EMF
                using (PrintDocument pd = new PrintDocument())
                {
                    pd.PrinterSettings.PrinterName = "Microsoft Print to PDF"; // Temporary
                    pd.PrintPage += (sender, e) =>
                    {
                        Metafile pageImage = new Metafile(emfStream);
                        e.Graphics.DrawImage(pageImage, e.MarginBounds);
                        pageImage.Dispose();
                    };

                    // Since we can't directly get raw data from PrintDocument,
                    // we use a different approach - save EMF as bitmap and use ESC/POS image command
                    return ConvertBitmapToEscPos(emfStream);
                }
            }
        }

        private byte[] ConvertBitmapToEscPos(Stream emfStream)
        {
            // Convert EMF to Bitmap first
            using (Metafile metafile = new Metafile(emfStream))
            {
                // Get dimensions (80mm width = 576 dots at 203 DPI typical for thermal printers)
                int maxWidth = 576;
                int width = Math.Min(metafile.Width, maxWidth);
                int height = (int)((float)metafile.Height / metafile.Width * width);

                using (Bitmap bitmap = new Bitmap(width, height))
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.White);
                    g.DrawImage(metafile, 0, 0, width, height);

                    // Convert bitmap to ESC/POS raster image command
                    return GetEscPosImageData(bitmap);
                }
            }
        }

        private byte[] GetEscPosImageData(Bitmap bitmap)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                // ESC/POS command for raster image: GS v 0
                byte[] header = new byte[] { 0x1D, 0x76, 0x30, 0x00 };

                int width = bitmap.Width;
                int height = bitmap.Height;

                // Calculate bytes per line (width in dots / 8)
                int bytesPerLine = (width + 7) / 8;

                // Header: GS v 0 (xL, xH, yL, yH, [data])
                byte xL = (byte)(bytesPerLine % 256);
                byte xH = (byte)(bytesPerLine / 256);
                byte yL = (byte)(height % 256);
                byte yH = (byte)(height / 256);

                ms.WriteByte(0x1D); // GS
                ms.WriteByte(0x76); // v
                ms.WriteByte(0x30); // 0
                ms.WriteByte(0x00); // 0 (normal mode)
                ms.WriteByte(xL);
                ms.WriteByte(xH);
                ms.WriteByte(yL);
                ms.WriteByte(yH);

                // Convert bitmap to monochrome (1-bit per pixel)
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < bytesPerLine; x++)
                    {
                        byte data = 0;
                        for (int bit = 0; bit < 8; bit++)
                        {
                            int pixelX = x * 8 + bit;
                            if (pixelX < width)
                            {
                                Color pixel = bitmap.GetPixel(pixelX, y);
                                // If pixel is dark (not white), set the bit
                                if (pixel.GetBrightness() < 0.5)
                                {
                                    data |= (byte)(0x80 >> bit);
                                }
                            }
                        }
                        ms.WriteByte(data);
                    }
                }

                // Add line feed after image
                ms.WriteByte(0x0A);

                return ms.ToArray();
            }
        }

        public void Dispose()
        {
            if (m_streams != null)
            {
                foreach (Stream stream in m_streams)
                {
                    stream.Close();
                }
                m_streams = null;
            }
            if (m_report != null)
            {
                m_report.Dispose();
            }
        }
    }
}
