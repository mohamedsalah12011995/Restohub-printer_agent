using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using PrintingAgent.Models;

namespace PrintingAgent.Printing
{
    internal sealed class MainPrintExecutor : IPrintExecutor
    {
        public Task<bool> PrintAsync(
            PrintRecord job,
            byte[] logoBytes,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Main.SendToPrinter(job, logoBytes);
        }
    }

    internal sealed class MainPrintStatusClient : IPrintStatusClient
    {
        public Task<bool> SetPrintedAsync(
            OrderRDLC printData,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Main.SetPrintedOrderItems(printData);
        }
    }

    internal sealed class MainPrintObserver : IPrintJobObserver
    {
        public Task OnPrintSucceededAsync(
            PersistedPrintJob job,
            PersistedPrintRecord record,
            CancellationToken cancellationToken)
        {
            var printRecord = record.Job;
            var printer = printRecord?.Printer;
            var printerLabel = DescribePrinter(printer);

            Main.ChangeGridData(
                Main.Instance.dgv1,
                "Printed",
                job.OrderId.ToString(),
                printerLabel,
                DateTime.Now.ToString(),
                Color.LightGreen);

            Main.AddLog("PrintQueue", $"Order #{job.OrderId} printed on {printerLabel}.");

            if (printRecord?.Printer?.IsDefault != true ||
                printRecord.PrintData == null ||
                string.IsNullOrWhiteSpace(printRecord.PrintData.CustomerPhone) ||
                cancellationToken.IsCancellationRequested)
                return Task.CompletedTask;

            // WhatsApp delivery is best effort. Do not hold up the print worker or the
            // next order's status synchronization while an offline HTTP call times out.
            _ = Task.Run(() => SendWhatsAppDocumentAsync(job, printRecord));
            return Task.CompletedTask;
        }

        private static async Task SendWhatsAppDocumentAsync(
            PersistedPrintJob job,
            PrintRecord printRecord)
        {
            try
            {
                var logoBytes = string.IsNullOrEmpty(job.LogoBase64)
                    ? Array.Empty<byte>()
                    : Convert.FromBase64String(job.LogoBase64);

                var deviceInfo = Main.GetReportSize(printRecord);
                using (var report = Main.GenerateReport(printRecord, logoBytes))
                {
                    var pdf = report.Render("PDF", deviceInfo);
                    var sent = await Main.SendWhatsAppMessage(
                        pdf,
                        new[] { printRecord.PrintData.CustomerPhone },
                        "Order_" + printRecord.PrintData.SerialNo);

                    await Main.MarkAsSended(
                        job.OrderId,
                        sent,
                        printRecord.PrintData.CustomerPhone);
                }
            }
            catch (Exception ex)
            {
                // WhatsApp delivery is best effort and must never cause a successfully
                // printed order to be printed again.
                Main.AddLog("PrintQueue", $"WhatsApp document for order #{job.OrderId} failed: {ex.Message}");
            }
        }

        public void OnPrintFailed(
            PersistedPrintJob job,
            PersistedPrintRecord record,
            string error,
            bool finalAttempt)
        {
            var printerLabel = DescribePrinter(record?.Job?.Printer);

            Main.ChangeGridData(
                Main.Instance.dgv1,
                finalAttempt ? "Print Failed" : "Print Retry",
                job.OrderId.ToString(),
                printerLabel,
                DateTime.Now.ToString(),
                Color.LightPink);

            Main.AddLog(
                "PrintQueue",
                finalAttempt
                    ? $"Order #{job.OrderId} failed after its automatic retry budget on {printerLabel}: {error}. Use Log to retry it manually."
                    : $"Order #{job.OrderId} will be retried on {printerLabel}: {error}");

            if (finalAttempt)
            {
                Main.AddFailedPrint(
                    job.OrderId,
                    $"Failed on {printerLabel}: {error}",
                    record?.DocumentKey,
                    false);
            }
        }

        public void OnPrintAmbiguous(
            PersistedPrintJob job,
            PersistedPrintRecord record,
            string error)
        {
            var printerLabel = DescribePrinter(record?.Job?.Printer);

            Main.ChangeGridData(
                Main.Instance.dgv1,
                "Outcome Unknown",
                job.OrderId.ToString(),
                printerLabel,
                DateTime.Now.ToString(),
                Color.Orange);

            Main.AddLog(
                "PrintQueue",
                $"Order #{job.OrderId} on {printerLabel} has an unknown physical outcome. " +
                "Check the printer, then resolve it from the Log window. Automatic retry is disabled. " + error);

            Main.AddFailedPrint(
                job.OrderId,
                $"Outcome unknown on {printerLabel}. The receipt may already have printed. " +
                "Open Log and resolve it: mark printed without reprinting, or retry only after checking the printer.",
                record?.DocumentKey,
                true);
        }

        private static string DescribePrinter(PrinterDto printer)
        {
            if (printer == null)
                return "unknown printer";

            return string.IsNullOrWhiteSpace(printer.Name)
                ? printer.IPAddress ?? "unknown printer"
                : printer.Name;
        }
    }
}
