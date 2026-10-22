using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Reporting.WebForms;
using PrintingAgent.Models;

namespace PrintingAgent.Tests
{
    /// <summary>
    /// Builds the same report parameters and data source that Main.GenerateReport
    /// uses, but with a full RDLC path so the test can run from the test output
    /// directory. This avoids changing the production report-path behavior.
    /// </summary>
    internal static class RdlcTestReport
    {
        // A valid 1x1 transparent PNG. The RDLC logo expression expects a
        // base64-encoded image and its MIME type is image/png.
        public const string OnePixelPngBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";

        public static LocalReport Create(PrintRecord record, byte[] logoBytes)
        {
            if (record?.PrintData == null)
                throw new ArgumentException("A print record with order data is required.", nameof(record));

            var report = new LocalReport
            {
                ReportPath = FindReportPath("OrderReceipt.rdlc")
            };

            report.SetParameters(new[]
            {
                new ReportParameter("BranchName", record.PrintData.BranchName),
                new ReportParameter("SerialNo", record.PrintData.SerialNo),
                new ReportParameter("CustomerName", record.PrintData.CustomerName),
                new ReportParameter("TotalAmount", record.PrintData.TotalAmount),
                new ReportParameter("DateCreated", record.PrintData.DateCreated),
                new ReportParameter("DateTime", record.PrintData.DateTime),
                new ReportParameter("Car", record.PrintData.Car),
                new ReportParameter(
                    "LogoUrl",
                    Convert.ToBase64String(logoBytes ?? Array.Empty<byte>())),
                new ReportParameter("CustomerPhone", record.PrintData.CustomerPhone),
                new ReportParameter("DeliveryPartner", record.PrintData.DeliveryPartner),
                new ReportParameter("Discount", record.PrintData.Discount),
                new ReportParameter("OrderType", record.PrintData.OrderType),
                new ReportParameter("SubTotal", record.PrintData.SubTotal),
                new ReportParameter("Voucher", record.PrintData.Voucher),
                new ReportParameter("DiningTableName", record.PrintData.DiningTableName),
                new ReportParameter("ServiceFee", record.PrintData.ServiceFee)
            });

            report.DataSources.Add(new ReportDataSource(
                "DataSet1",
                record.PrintData.OrderItems ?? new List<OrderItemRDLC>()));

            return report;
        }

        public static string FindReportPath(string fileName)
        {
            var root = FindRepositoryRoot();
            var path = Path.Combine(root, "PrintingAgent", "RDLC", fileName);
            if (!File.Exists(path))
                throw new FileNotFoundException("RDLC test file was not found.", path);

            return path;
        }

        private static string FindRepositoryRoot()
        {
            var configured = Environment.GetEnvironmentVariable("PRINTING_AGENT_REPO_ROOT");
            if (!string.IsNullOrWhiteSpace(configured) && File.Exists(Path.Combine(configured, "PrintingAgent.sln")))
                return Path.GetFullPath(configured);

            var current = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (current != null)
            {
                if (File.Exists(Path.Combine(current.FullName, "PrintingAgent.sln")))
                    return current.FullName;

                current = current.Parent;
            }

            throw new InvalidOperationException(
                "Could not locate PrintingAgent.sln from the test output directory. " +
                "Set PRINTING_AGENT_REPO_ROOT when running outside the repository.");
        }
    }
}
