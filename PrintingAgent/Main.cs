using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Net.Sockets;
using System.Text;
using PrintingAgent.Models;
using PrintingAgent.Printing;
using System.Threading.Channels;
using Microsoft.Reporting.WebForms;
using PdfiumViewer;
using ESCPOS_NET.Emitters;
using ESCPOS_NET.Utilities;
using ESCPOS_NET.Extensions;
using ESCPOS_NET;
using Color = System.Drawing.Color;
using Microsoft.ReportingServices.Interfaces;
using System.Data.SqlClient;
using System.Net.Http;
using System.ComponentModel.Composition.Primitives;
using System.Linq;

namespace PrintingAgent
{
    public partial class Main : Form
    {
        public const int WM_NCLBUTTONDOWN = 0xA1;
        public const int HT_CAPTION = 0x2;

        [DllImportAttribute("user32.dll")]
        public static extern int SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

        [DllImportAttribute("user32.dll")]
        public static extern bool ReleaseCapture();

        public Main(string[] args)
        {
            InitializeComponent();
            Instance = this;

        }
        public static Main Instance { get; private set; }
        public bool StopPrinting = false;
        public bool PausePrinting = false;

        //   public Queue<int> Orders = new Queue<int>();
        public static string[] settingArg;

        public static Setting Setting = new Setting("", "", "", "", "","","");


        public static Auth auth = new Auth("", "", "", "", false);
        public List<string> onLineUsers = new List<string>();

        public bool connected = false;


        public static List<LogEx> logs = new List<LogEx>();
        public static List<FailedPrint> FailedPrints = new List<FailedPrint>();

        public static List<LogEx> status = new List<LogEx>();


        #region signalr

        public HubConnection Connection;



        public async Task InitSignalR()
        {
            try
            {
                AddLog("SignalR", "Connecting to the backend hub.");

                Connection = new HubConnectionBuilder()
                    .WithUrl(Setting.ServerURL + Setting.SignalrURL)
                    .WithAutomaticReconnect()
                    .AddJsonProtocol()
                    .ConfigureLogging(logging =>
                    {
                        logging.SetMinimumLevel(LogLevel.Warning);
                        logging.AddProvider(new SignalRLoggerProvider(
                            (level, category, message) =>
                                AddLog("SignalR", $"{level} {category}: {message}")));
                    })
                    .Build();

                // The backend sends the order id plus an optional OrderRDLC payload.
                // The payload is deliberately ignored here: the durable queue fetches
                // the canonical payload from GetOrderRDLC before accepting the job.
                PrintEventContract.Register(Connection, HandlePrintNotification);

                Connection.On<string>("Register", res =>
                {
                    try
                    {
                        AddLog("SignalR", $"Backend registration message: {res}.");
                        this.Invoke(() =>
                        {
                            ChangeLabelInfo(statusLb, res);
                            lock (status)
                                status.Add(new LogEx("Register", res, DateTime.Now));
                        });
                    }
                    catch (Exception ex)
                    {
                        AddLog("SignalR", $"Could not display registration message: {ex.GetType().Name}: {ex.Message}");
                    }
                });

                Connection.Reconnected += async (id) =>
                {
                    AddLog("SignalR", $"Connection re-established; re-registering the agent (connection {id ?? "unknown"}).");

                    try
                    {
                        var res = await Connection.InvokeAsync<string>(
                            "Register",
                            auth.BranchPrintingCode);

                        AddLog("SignalR", $"Agent re-registered: {res}.");
                        this.Invoke(() =>
                        {
                            ChangeLabelInfo(statusLb, "Reconnect - " + res);
                            lock (status)
                                status.Add(new LogEx("Reconnect", res, DateTime.Now));
                        });
                    }
                    catch (Exception ex)
                    {
                        AddLog("SignalR", $"Reconnect registration failed: {ex.GetType().Name}: {ex.Message}");
                    }
                };

                Connection.Reconnecting += error =>
                {
                    AddLog("SignalR", $"Connection lost; reconnecting. {error?.GetType().Name}: {error?.Message}");
                    try
                    {
                        this.Invoke(() =>
                        {
                            ChangeLabelInfo(statusLb, "Reconnecting...");
                        });
                    }
                    catch (Exception ex)
                    {
                        AddLog("SignalR", $"Could not update reconnect status: {ex.GetType().Name}: {ex.Message}");
                    }

                    return Task.CompletedTask;
                };

                Connection.Closed += error =>
                {
                    AddLog(
                        "SignalR",
                        error == null
                            ? "Connection closed."
                            : $"Connection closed: {error.GetType().Name}: {error.Message}");

                    try
                    {
                        this.Invoke(() =>
                        {
                            ChangeLabelInfo(statusLb, "Connection Closed");
                            connected = false;
                            btnStart.Enabled = true;
                        });
                    }
                    catch (Exception ex)
                    {
                        AddLog("SignalR", $"Could not update closed status: {ex.GetType().Name}: {ex.Message}");
                    }

                    return Task.CompletedTask;
                };

                await Connection.StartAsync();
                AddLog("SignalR", "Connection established; registering the agent.");

                var reg = await Connection.InvokeAsync<string>(
                    "Register",
                    auth.BranchPrintingCode);

                AddLog("SignalR", $"Agent registered: {reg}.");
                ChangeLabelInfo(statusLb, reg);

                lock (status)
                    status.Add(new LogEx("Register", reg, DateTime.Now));

                connected = true;
                EnsureOrderIntakeWorker();
            }
            catch (Exception ex)
            {
                connected = false;
                AddLog("InitSignalR", ex.ToString());
                AddLog("SignalR", $"Connection failed: {ex.GetType().Name}: {ex.Message}");
                ChangeLabelInfo(statusLb, "Connection failed: " + ex.Message);

                if (!IsDisposed)
                {
                    btnStart.Enabled = true;
                    btnPause.Enabled = false;
                }
            }

        }
        #endregion

        private void HandlePrintNotification(int orderId, object inlinePayload)
        {
            try
            {
                if (!PrintEventIntake.TryEnqueue(_printChannel.Writer, orderId, out var error))
                {
                    AddLog("SignalR", $"Print event rejected: {error}.");
                    return;
                }

                // The inline payload is intentionally ignored. Only the canonical
                // GetOrderRDLC payload is allowed into the durable queue.
                AddLog(
                    "SignalR",
                    $"Print event received for order #{orderId}; queued for canonical payload retrieval. " +
                    "Inline payload was ignored.");

                ChangeGridData(
                    dgv1,
                    "NewOrder",
                    orderId.ToString(), "",
                    DateTime.Now.ToString(),
                    Color.LightBlue);
            }
            catch (Exception ex)
            {
                AddLog(
                    "SignalR",
                    $"Print event for order #{orderId} failed before intake: {ex.GetType().Name}: {ex.Message}");
            }
        }

        public static readonly Channel<(int orderId, int times, bool retryFailedOnly, string documentKey)> _printChannel =
            Channel.CreateUnbounded<(int orderId, int times, bool retryFailedOnly, string documentKey)>();

        private static readonly CancellationTokenSource _lifetimeCts = new CancellationTokenSource();

        private static PrintJobStore _printJobStore;
        private static PrintJobCoordinator _printJobCoordinator;
        private static QueueDirectoryLock _queueDirectoryLock;
        private static bool _intakeWorkerStarted;

        // 1x1 transparent PNG. Used when a receipt has no logo URL or its logo cannot
        // be downloaded, so the order can still be persisted and rendered offline.
        private static readonly byte[] PlaceholderLogo = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

        private void EnsureOrderIntakeWorker()
        {
            if (_intakeWorkerStarted)
                return;

            _intakeWorkerStarted = true;
            _ = Task.Run(StartPrintingWorker);
        }

        async Task StartPrintingWorker()
        {
            try
            {
                while (await _printChannel.Reader.WaitToReadAsync(_lifetimeCts.Token))
                {
                    while (_printChannel.Reader.TryRead(out var order))
                    {
                        while (PausePrinting)
                            await Task.Delay(1000, _lifetimeCts.Token);

                        await PrintOrderAsync(order.orderId, order.times, order.retryFailedOnly, order.documentKey);
                        await Task.Delay(3000, _lifetimeCts.Token);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Agent is shutting down.
            }
            catch (Exception ex)
            {
                _intakeWorkerStarted = false;
                AddLog("PrintingWorker", ex.ToString());
            }
        }

        private async Task PrintOrderAsync(
            int orderId,
            int times,
            bool retryFailedOnly,
            string documentKey)
        {
            if (_printJobStore == null)
            {
                AddLog("PrintOrderAsync", $"Order #{orderId} was not accepted because the durable print queue is unavailable.");
                AddFailedPrint(orderId, "Durable print queue unavailable.", documentKey, false);
                return;
            }

            if (retryFailedOnly)
            {
                try
                {
                    if (!_printJobStore.RetryFailedDocument(orderId, documentKey, DateTime.UtcNow))
                    {
                        AddFailedPrint(
                            orderId,
                            "Could not retry: the document is already printed, already active, or no longer failed. " +
                            "No successful document was reprinted.",
                            documentKey,
                            false);
                        return;
                    }

                    _printJobCoordinator?.Notify();
                    ChangeGridData(
                        dgv1,
                        "Retry Queued",
                        orderId.ToString(),
                        string.IsNullOrWhiteSpace(documentKey) ? "persisted document" : documentKey,
                        DateTime.Now.ToString(),
                        Color.Goldenrod);
                    AddLog("PrintOrderAsync", $"Order #{orderId} was queued for explicit retry from its persisted payload.");
                }
                catch (Exception ex)
                {
                    AddLog("PrintOrderAsync", $"Explicit retry for order #{orderId} failed: {ex}");
                    AddFailedPrint(
                        orderId,
                        "The saved document could not be queued for retry: " + ex.Message,
                        documentKey,
                        false);
                }

                return;
            }

            if (times > 5)
            {
                AddLog("PrintOrderAsync", $"Order #{orderId} failed after 5 attempts to obtain its print payload.");
                AddFailedPrint(orderId, "Failed to obtain print payload from API.", documentKey, false);
                return;
            }

            try
            {
                AddLog(
                    "Intake",
                    $"Order #{orderId}: fetching the canonical payload (attempt {times} of 6).");

                var url =
                    $"{Setting.ServerURL}{Setting.GetOrderRecipeAPI}/{orderId}";

                var responseJson =
                    await HttpHelper.Get(url, auth.Token);

                var apiRes =
                    JsonConvert.DeserializeObject<PrintResult>(responseJson);

                if (apiRes?.Header?.Success != true)
                {
                    AddLog("PrintOrderAsync", apiRes?.Header?.Message ?? $"Order #{orderId} payload request was not successful.");
                    AddLog(
                        "Intake",
                        $"Order #{orderId}: payload request failed; scheduling intake attempt {times + 1} of 6.");
                    await _printChannel.Writer.WriteAsync((orderId, times + 1, false, null));
                    return;
                }

                AddLog("Intake", $"Order #{orderId}: canonical payload retrieved.");

                var records = new List<PrintRecord>();

                if (apiRes.Data != null)
                {
                    foreach (var job in apiRes.Data)
                    {
                        if (job?.PrintData == null || job.Printer == null)
                        {
                            AddLog("PrintOrderAsync", $"Order #{orderId} contained an incomplete print record; it was skipped.");
                            continue;
                        }

                        if (job.PrintData.IsSelfOrder == true)
                        {
                            AddLog("PrintOrderAsync", $"Order #{orderId} is a self-order; this agent skips it, matching the existing behavior.");
                            continue;
                        }

                        job.PrintData.OrderItems = job.PrintData.OrderItems ?? new List<OrderItemRDLC>();

                        if (job.Printer.IsDefault != true)
                        {
                            job.PrintData.OrderItems = job.PrintData.OrderItems
                                .Where(item => item.IsPrinted == false)
                                .ToList();

                            if (job.PrintData.OrderItems.Count == 0)
                                continue;
                        }

                        records.Add(job);
                    }
                }

                if (records.Count == 0)
                {
                    AddLog("PrintOrderAsync", $"Order #{orderId} did not produce any printer job.");
                    AddLog("Intake", $"Order #{orderId}: payload contained no printable document; no job was accepted.");
                    return;
                }

                AddLog("Intake", $"Order #{orderId}: payload contains {records.Count} printable document(s).");

                var logoBytes = PlaceholderLogo;
                var logoUrl = records
                    .Select(job => job.PrintData.LogoUrl)
                    .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

                if (!string.IsNullOrWhiteSpace(logoUrl))
                {
                    try
                    {
                        var downloadedLogo = await HttpHelper.GetBytes(ResolveLogoUrl(logoUrl));
                        if (!IsUsableLogo(downloadedLogo))
                            throw new InvalidDataException("The logo response was empty or was not a supported image.");

                        logoBytes = downloadedLogo;
                    }
                    catch (Exception ex)
                    {
                        // The order is more important than its decorative logo. Queue it
                        // with a valid transparent image so a logo/CDN outage cannot
                        // discard a paid order or make the RDLC renderer fail.
                        logoBytes = PlaceholderLogo;
                        AddLog(
                            "PrintOrderAsync",
                            $"Order #{orderId} was queued without its logo because '{logoUrl}' could not be downloaded " +
                            $"({ex.GetType().Name}).");
                    }
                }

                var persistedJob = _printJobStore.Accept(
                    orderId,
                    records,
                    logoBytes,
                    auth.BranchPrintingCode,
                    DateTime.UtcNow);

                if (persistedJob == null)
                {
                    AddLog(
                        "Intake",
                        $"Order #{orderId}: the durable queue rejected the job (active duplicate or unavailable).");
                    return;
                }

                _printJobCoordinator?.Notify();

                ChangeGridData(
                    dgv1,
                    "Queued",
                    orderId.ToString(),
                    string.Join(", ", records.Select(job => job.Printer.Name ?? job.Printer.IPAddress)),
                    DateTime.Now.ToString(),
                    Color.LightBlue);

                AddLog("PrintOrderAsync", $"Order #{orderId} accepted and persisted for {records.Count} printer job(s).");
            }
            catch (Exception ex)
            {
                // Do not log the response body or exception ToString here: HTTP
                // failures can contain order data. The type and retry stage are
                // sufficient to make the failure observable without leaking it.
                AddLog("PrintOrderAsync", $"Order #{orderId} intake failed: {ex.GetType().Name}.");
                AddLog(
                    "Intake",
                    $"Order #{orderId}: intake attempt {times} failed ({ex.GetType().Name}); " +
                    $"scheduling attempt {times + 1} of 6.");
                await _printChannel.Writer.WriteAsync((orderId, times + 1, false, null));
            }
        }

        public static async Task<bool> SendToPrinter(PrintRecord job, byte[] logoBytes)
        {
            if (job?.PrintData == null || job.Printer == null)
                throw new InvalidOperationException("Print job is missing order data or printer configuration.");

            if (string.IsNullOrWhiteSpace(job.Printer.IPAddress))
                throw new InvalidOperationException("Printer IP address is not configured.");

            if (!int.TryParse(job.Printer.Port, out var port) || port <= 0 || port > 65535)
                port = 9100;

            var deviceInfo = GetReportSize(job);
            LocalReport report = null;
            NetworkRDLCPrinter printer = null;

            try
            {
                report = GenerateReport(job, logoBytes);
                printer = new NetworkRDLCPrinter(job.Printer.IPAddress, port, deviceInfo);
                return await printer.Print(report);
            }
            finally
            {
                // Disposal happens after the report was sent. A cleanup error must not
                // turn a successful physical print into a retryable failure. If report
                // generation failed, NetworkRDLCPrinter never took ownership of it.
                try
                {
                    if (printer != null)
                        printer.Dispose();
                    else
                        report?.Dispose();
                }
                catch (Exception ex)
                {
                    AddLog("SendToPrinter", "Printer cleanup failed after the print attempt: " + ex);
                }
            }
        }

        public static string GetReportSize(PrintRecord job)
        {
            var pageHieght = job.Printer?.IsDefault == true ? 6 : 3;
            var itemCount = job.PrintData?.OrderItems?.Count ?? 0;
            var pageHeight = (pageHieght + itemCount / 2.5)
                .ToString("0.##", CultureInfo.InvariantCulture);
            var deviceInfo = @$"
            <DeviceInfo>
                <OutputFormat>EMF</OutputFormat>
                <PageWidth>3.15in</PageWidth>
                <PageHeight>{pageHeight}in</PageHeight>
                <MarginTop>0.0in</MarginTop>
                <MarginBottom>0.0in</MarginBottom>
                <MarginLeft>0.0in</MarginLeft>
                <MarginRight>0.0in</MarginRight>
            </DeviceInfo>";
            return deviceInfo;
        }

        public static LocalReport GenerateReport(PrintRecord job, byte[] logoBytes)
        {
            LocalReport report = new LocalReport();
            try
            {
                if (job.Printer.IsDefault == true)
                {
                    if (job.PrintData.OrderType == "DineIn")
                        report.ReportPath = "DineInReceipt.rdlc";
                    else if (job.PrintData.OrderType == "DriveThru")
                        report.ReportPath = "DriveThruReceipt.rdlc";
                    else
                        report.ReportPath = "OrderReceipt.rdlc";
                }
                else
                {
                    report.ReportPath = "SubOrderReceipt.rdlc";
                }

                report.SetParameters(
                [
                    new ReportParameter("BranchName", job.PrintData.BranchName),
                    new ReportParameter("SerialNo", job.PrintData.SerialNo),
                    new ReportParameter("CustomerName", job.PrintData.CustomerName),
                    new ReportParameter("TotalAmount", job.PrintData.TotalAmount),
                    new ReportParameter("DateCreated", job.PrintData.DateCreated),
                    new ReportParameter("DateTime", job.PrintData.DateTime),
                    new ReportParameter("Car", job.PrintData.Car),
                    new ReportParameter("LogoUrl", Convert.ToBase64String(logoBytes ?? Array.Empty<byte>())),
                    new ReportParameter("CustomerPhone", job.PrintData.CustomerPhone),
                    new ReportParameter("DeliveryPartner", job.PrintData.DeliveryPartner),
                    new ReportParameter("Discount", job.PrintData.Discount),
                    new ReportParameter("OrderType", job.PrintData.OrderType),
                    new ReportParameter("SubTotal", job.PrintData.SubTotal),
                    new ReportParameter("Voucher", job.PrintData.Voucher),
                    new ReportParameter("DiningTableName", job.PrintData.DiningTableName),
                    new ReportParameter("ServiceFee", job.PrintData.ServiceFee)
                ]);
                report.DataSources.Add(
                    new ReportDataSource("DataSet1", job.PrintData.OrderItems ?? new List<OrderItemRDLC>()));
                return report;
            }
            catch
            {
                // NetworkRDLCPrinter takes ownership after this method returns. If
                // report setup fails, nobody else can release it.
                try
                {
                    report.Dispose();
                }
                catch
                {
                }

                throw;
            }
        }

        public static async Task MarkAsSended(int orderId, bool SuccessSend,string phone)
        {
            if (SuccessSend)
                ChangeGridData(Main.Instance.dgv1, $"WhatsApp Sent", orderId.ToString(),phone, DateTime.Now.ToString(), Color.LightGreen);
            else
                ChangeGridData(Main.Instance.dgv1, $"WhatsApp Failed", orderId.ToString(),phone, DateTime.Now.ToString(), Color.LightPink);

            await Task.CompletedTask;
        }

        public async Task Stop()
        {
            if (Connection != null)
                await Connection.DisposeAsync();
        }

        public static void AddLog(string function, string message)
        {
            lock (logs)
            {
                logs.Add(new LogEx(function, message, DateTime.Now));
            }
        }

        public static void AddFailedPrint(int orderId, string message)
        {
            AddFailedPrint(orderId, message, null, false);
        }

        public static void AddFailedPrint(int orderId, string message, string documentKey, bool ambiguous)
        {
            lock (FailedPrints)
            {
                FailedPrints.Add(new FailedPrint(orderId, message, DateTime.Now, documentKey, ambiguous));
            }
        }

        /// <summary>
        /// Resolves an ambiguous print as already printed without sending any bytes.
        /// The normal status-sync path then updates the backend.
        /// </summary>
        public static bool MarkAmbiguousAsPrinted(int orderId, string documentKey)
        {
            if (_printJobStore == null)
            {
                AddLog("PrintQueue", $"Cannot resolve order #{orderId}: the durable queue is unavailable.");
                return false;
            }

            try
            {
                var resolved = _printJobStore.MarkAmbiguousAsPrinted(orderId, documentKey, DateTime.UtcNow);
                if (resolved)
                {
                    AddLog("PrintQueue", $"Order #{orderId} ambiguous print was marked printed manually; no reprint was performed.");
                    _printJobCoordinator?.Notify();
                }

                return resolved;
            }
            catch (Exception ex)
            {
                AddLog("PrintQueue", $"Could not resolve ambiguous print for order #{orderId}: {ex}");
                return false;
            }
        }

        public static async Task<bool> SendWhatsAppMessage(byte[] pdf, string[] numbers,string orderNo)
        {
            try
            {
                using var form = new MultipartFormDataContent();
                var stream = new MemoryStream(pdf)
                {
                    Position = 0
                };

                var fileContent = new StreamContent(stream);
                fileContent.Headers.ContentType =
                    new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");

                form.Add(fileContent, "File", $"{orderNo}.pdf");

                foreach (var number in numbers)
                    form.Add(new StringContent(number), "Numbers");

                form.Add(new StringContent(orderNo), "Message");

                var responseJson = await HttpHelper.Post($"{Setting.ServerURL}{Setting.WhatsAppSendDocumentAPI}", form, auth.Token);

                return JsonConvert.DeserializeObject<bool>(responseJson);
            }
            catch(Exception ex)
            {
                AddLog("SendWhatsAppMessage", ex.ToString());
                return false;
            }
         }

        public static async Task<bool> SetPrintedOrderItems(OrderRDLC printData)
        {
            try
            {
                var responseJson = await HttpHelper.Post($"{Setting.ServerURL}{Setting.UpdateOrderPrintingStatusAPI}", printData, auth.Token);
                var apiRes = JsonConvert.DeserializeObject<PrintResult>(responseJson);
                return apiRes?.Header?.Success ?? false;
            }
            catch (Exception ex)
            {
                AddLog("SetPrintedOrderItems", ex.ToString());
                return false;
            }
        }


        #region delegates


        delegate void DataGridViewChange(DataGridView ctrl, string status, string orderId, string printer, string date, Color color);
        public static void ChangeGridData(DataGridView ctrl, string status, string orderId,string printer, string date, Color color)
        {
            try
            {
                if (ctrl.InvokeRequired)
                {
                    DataGridViewChange del = new DataGridViewChange(ChangeGridData);
                    ctrl.Invoke(del, ctrl, status, orderId,printer, date, color);
                }
                else
                {
                    ctrl.Rows.Add(status, orderId,printer, date);
                    ctrl.Rows[ctrl.Rows.Count - 1].DefaultCellStyle.BackColor = color;
                    ctrl.FirstDisplayedScrollingRowIndex = ctrl.RowCount - 1;
                }
            }
            catch
            { }
        }


        delegate void LabelInfo(Label ctrl, string text);
        public static void ChangeLabelInfo(Label ctrl, string text)
        {
            try
            {
                if (ctrl.InvokeRequired)
                {
                    LabelInfo del = new LabelInfo(ChangeLabelInfo);
                    ctrl.Invoke(del, ctrl, text);
                }
                else
                {
                    ctrl.Text = text;
                }
            }
            catch
            { }

        }

        #endregion

        #region Main
        private void MOVE_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                _ = SendMessage(Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
            }
        }

        private void MINIMIZEB_Click(object sender, EventArgs e)
        {
            WindowState = FormWindowState.Minimized;
        }

        private void CLOSEB_Click(object sender, EventArgs e)
        {
            _queueDirectoryLock?.Dispose();
            _queueDirectoryLock = null;
            Application.Exit();
            Environment.Exit(1);
        }

        // [Obsolete]
        private async void BtnStart_Click(object sender, EventArgs e)
        {
            btnStart.Enabled = false;
            btnPause.Enabled = true;

            connected = false;
            await InitSignalR();
        }


        public static void GetSavedSettings()
        {
            try
            {

                string[] file = Directory.GetFiles(@"" + $"{Environment.CurrentDirectory}/", "AppSettings.json", SearchOption.TopDirectoryOnly);

                if (file.Length > 0)
                {
                    Setting = JsonConvert.DeserializeObject<Setting>(File.ReadAllText(file[0]));
                }
                else
                {
                    MessageBox.Show("AppSettings.json Not Found");
                }

            }
            catch (Exception ex)
            {
                AddLog("GetSavedSettings", ex.ToString());
                MessageBox.Show(ex + "");
            }
        }

        private bool InitializePrintQueue()
        {
            if (_printJobStore != null)
                return true;

            QueueDirectoryLock queueLock = null;

            try
            {
                var queueDirectory = ResolveQueueDirectory();

                if (!QueueDirectoryLock.TryAcquire(queueDirectory, out queueLock, out var lockError))
                    throw new InvalidOperationException(lockError);

                _queueDirectoryLock = queueLock;

                _printJobStore = new PrintJobStore(
                    queueDirectory,
                    Setting.MaxPrintAttempts ?? 5,
                    log: QueueLog);

                _printJobCoordinator = new PrintJobCoordinator(
                    _printJobStore,
                    new MainPrintExecutor(),
                    new MainPrintStatusClient(),
                    new MainPrintObserver(),
                    log: QueueLog,
                    isPaused: () => PausePrinting);

                var recovered = _printJobStore.GetAll().Count;

                _printJobCoordinator.Start();
                AddLog("PrintQueue", $"Durable print queue started at '{queueDirectory}'.");

                if (recovered > 0)
                    AddLog("PrintQueue", $"Recovered {recovered} queued order(s) from the previous agent session.");

                return true;
            }
            catch (Exception ex)
            {
                queueLock?.Dispose();
                _queueDirectoryLock = null;
                AddLog("PrintQueue", "Durable print queue could not be initialized: " + ex);
                _printJobCoordinator = null;
                _printJobStore = null;
                ChangeLabelInfo(statusLb, "Durable queue unavailable");
                MessageBox.Show(
                    "The durable print queue could not be initialized. PrintingAgent will close because it cannot accept orders safely.\n\n" + ex.Message,
                    "Print queue error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return false;
            }
        }

        private static bool IsUsableLogo(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                return false;

            try
            {
                using (var stream = new MemoryStream(bytes))
                using (var image = System.Drawing.Image.FromStream(
                    stream,
                    useEmbeddedColorManagement: false,
                    validateImageData: true))
                {
                    return image.Width > 0 && image.Height > 0;
                }
            }
            catch
            {
                // A 200 response can still be an HTML error page or a format the
                // RDLC image control cannot render. Use the placeholder instead of
                // making an otherwise valid order unprintable.
                return false;
            }
        }

        private static string ResolveLogoUrl(string logoUrl)
        {
            if (Uri.TryCreate(logoUrl, UriKind.Absolute, out _))
                return logoUrl;

            if (!string.IsNullOrWhiteSpace(Setting.ServerURL) &&
                Uri.TryCreate(Setting.ServerURL, UriKind.Absolute, out var baseUri) &&
                Uri.TryCreate(baseUri, logoUrl, out var resolved))
            {
                return resolved.ToString();
            }

            return logoUrl;
        }

        private static string ResolveQueueDirectory()
        {
            var configured = Setting.QueueDirectory;
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return Path.IsPathRooted(configured)
                    ? configured
                    : Path.Combine(Environment.CurrentDirectory, configured);
            }

            return Path.Combine(Environment.CurrentDirectory, "PrintQueue");
        }

        private static void QueueLog(string message)
        {
            AddLog("PrintQueue", message);
        }


        #endregion


        private void Main_Load(object sender, EventArgs e)
        {
            GetSavedSettings();

            // Durable jobs are local, already accepted orders. Start their worker before
            // the cloud login dialog so a restart while offline can still recover and
            // print them. SignalR and authenticated backend calls remain unchanged.
            if (!InitializePrintQueue())
            {
                BeginInvoke(new Action(Close));
                return;
            }
            EnsureOrderIntakeWorker();

            Login lgn = new Login();
            lgn.ShowDialog();

            if (!auth.IsAuth)
            {
                btnStart.Enabled = false;
                btnContinue.Enabled = false;
                btnPause.Enabled = false;
                btnStop.Enabled = false;
                //   button1.Enabled = false;
                //  button2.Enabled = false;
            }

            //  versionLb.Text = "V"+CurrentVersion;
            usernameLb.Text = auth.UserName;

            //  MessageBox.Show(String.Join(",", AutoResponse.Keys.Select(p => p.ToString()).ToArray()));
        }

        private void CONNECTT_Click(object sender, EventArgs e)
        {
            Status frmLog = new Status();
            frmLog.ShowDialog();
        }

        private void MESSAGET_Click(object sender, EventArgs e)
        {
            Log frmLog = new Log();
            frmLog.ShowDialog();
        }

        private void FILLPL_Paint(object sender, PaintEventArgs e)
        {

        }

        private void hopeSwitch1_CheckedChanged(object sender, EventArgs e)
        {


        }

        private async void btnStop_Click(object sender, EventArgs e)
        {
            StopPrinting = true;
            btnStart.Enabled = true;
            btnStart.Enabled = true;
            btnPause.Visible = true;
            btnPause.Enabled = false;
            btnContinue.Visible = false;
            connected = false;
            // Connection.StopAsync();

            await Stop();
        }

        private void btnContinue_Click(object sender, EventArgs e)
        {
            btnPause.Visible = true;
            btnContinue.Visible = false;
            PausePrinting = false;
            _printJobCoordinator?.Notify();
        }

        private void btnPause_Click(object sender, EventArgs e)
        {
            btnContinue.Visible = true;
            btnPause.Visible = false;
            PausePrinting = true;
        }

        private void button1_Click(object sender, EventArgs e)
        {
            PrintTest printTest = new PrintTest();
            printTest.ShowDialog();
        }
    }
}