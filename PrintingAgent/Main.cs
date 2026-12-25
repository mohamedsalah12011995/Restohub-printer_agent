using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Net.Sockets;
using System.Text;
using PrintingAgent.Models;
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


        public static readonly ConcurrentLogStore<LogEx> logs = new ConcurrentLogStore<LogEx>();
        public static readonly ConcurrentLogStore<FailedPrint> FailedPrints = new ConcurrentLogStore<FailedPrint>();

        public static readonly ConcurrentLogStore<LogEx> status = new ConcurrentLogStore<LogEx>();


        #region signalr

        public HubConnection Connection;
        private DurablePrintQueue _durableQueue;
        private DurablePrintClient _durableClient;
        private DurablePrintCoordinator _durableCoordinator;
        private StoredPrintDevice _printDevice;
        private readonly LogoCache _logoCache = new LogoCache();
        private readonly AgentLifecycleGate _initGate = new AgentLifecycleGate();
        private readonly PrinterStatusStore _printerStatuses = new PrinterStatusStore();
        private readonly ServerClock _serverClock = new ServerClock();
        private NotifyIcon _trayIcon;
        private readonly AuthRecoveryState _authRecovery = new AuthRecoveryState();
        private int _authPromptOpen;
        private readonly AmbiguousSignalTracker _ambiguousSignal = new AmbiguousSignalTracker();



        public async Task InitSignalR()
        {
            if (!_initGate.TryEnter())
            {
                if (_initGate.IsStopRequested)
                {
                    logs.Add(new LogEx("SignalR", "Start requested while stopping; waiting for loops to exit.", DateTime.Now));
                    await _initGate.WaitForExitAsync();
                    await InitSignalR();
                    return;
                }
                logs.Add(new LogEx("SignalR", "InitSignalR already running; duplicate start ignored.", DateTime.Now));
                return;
            }
            try
            {
                if (string.IsNullOrWhiteSpace(auth.Token))
                    throw new InvalidOperationException("401 Unauthorized: login token is missing.");
                if (Setting.DurableJobsEnabled)
                    await InitDurableAsync();

                Connection = new HubConnectionBuilder()
                    .WithUrl(Setting.ServerURL + Setting.SignalrURL, options =>
                    {
                        options.AccessTokenProvider = () => Task.FromResult(auth.Token);
                    })
                    .WithAutomaticReconnect()
                    .AddJsonProtocol()
                    .Build();

                // Current backend contract is Print(orderId, orderRDLC), with payload null today.
                // SignalR dispatches by registered arity, so register exactly that contract.
                Connection.On<int, object>("Print", async (orderId, ignoredPayload) =>
                {
                    // Durable mode owns printing via claim; ignoring legacy
                    // here prevents the same event printing twice.
                    if (!DurableModePolicy.ShouldHandleLegacyPrint(Setting.DurableJobsEnabled)) return;
                    await EnqueuePrintAsync(orderId);
                });

                Connection.On<PrintJobWakeup>("PrintJobWakeup", async wakeup =>
                {
                    if (!DurableModePolicy.ShouldHandleWakeup(Setting.DurableJobsEnabled) || _durableCoordinator == null) return;
                    await ReconcileDurableAsync("Wakeup");
                });

                Connection.On<string>("Register", res =>
                {
                    this.Invoke(() =>
                    {
                        ChangeLabelInfo(statusLb, res);
                        status.Add(new LogEx("Register", res, DateTime.Now));
                    });
                });

                Connection.Reconnected += async (id) =>
                {
                    await RegisterAsync("Reconnect");
                };

                Connection.Reconnecting += error =>
                {
                    this.Invoke(() =>
                    {
                        ChangeLabelInfo(statusLb, "Reconnecting...");
                    });

                    return Task.CompletedTask;
                };

                Connection.Closed += error =>
                {
                    connected = false;
                    var message = AuthFailure.IsUnauthorized(error)
                        ? "Session expired. Please login again."
                        : "Connection Closed";
                    this.Invoke(() => ChangeLabelInfo(statusLb, message));
                    return Task.CompletedTask;
                };

                await Connection.StartAsync();
                if (!await RegisterAsync("Register"))
                    return;
                if (_cts == null || _cts.IsCancellationRequested)
                    _cts = new CancellationTokenSource();

                if (Setting.DurableJobsEnabled)
                {
                    // Legacy workers/PrintTest have no lease or ACK and must
                    // never run beside durable claim printing.
                    await LoopSupervisor.RunAsync(new Func<CancellationToken, Task>[]
                    {
                        DurablePollLoopAsync, DurableHeartbeatLoopAsync
                    }, _cts.Token);
                }
                else
                {
                    await WorkerRunner.RunBothAsync(
                        () => StartPrintingWorker(_cts.Token),
                        () => StartUnPrintingWorker(_cts.Token));
                }
            }
            catch (OperationCanceledException ex)
            {
                connected = false;
                var message = _cts != null && _cts.IsCancellationRequested
                    ? "Agent stopped."
                    : "Agent loops cancelled unexpectedly: " + ex.Message;
                logs.Add(new LogEx("SignalR", message, DateTime.Now));
                AgentLog.Write("SignalR", message);
                ChangeLabelInfo(statusLb, message);
            }
            catch (Exception ex)
            {
                connected = false;
                var message = AuthFailure.IsUnauthorized(ex)
                    ? "Session expired. Please login again."
                    : ex.Message;
                logs.Add(new LogEx("SignalR", message, DateTime.Now));
                ChangeLabelInfo(statusLb, message);
                MessageBox.Show(message);
            }
            finally { _initGate.Exit(); }
        }

        private static readonly PrintDedupe _printDedupe = new PrintDedupe(TimeSpan.FromSeconds(5));

        private async Task EnqueuePrintAsync(int orderId)
        {
            if (!DurableModePolicy.ShouldHandleLegacyPrint(Setting.DurableJobsEnabled)) return;
            if (!_printDedupe.TryAccept(orderId, DateTimeOffset.UtcNow))
            {
                logs.Add(new LogEx("Print", $"Duplicate Print ignored for order #{orderId}", DateTime.Now));
                return;
            }

            await _printChannel.Writer.WriteAsync((orderId, 1));
            ChangeGridData(
                dgv1,
                "NewOrder",
                orderId.ToString(), "",
                DateTime.Now.ToString(),
                Color.LightBlue);
        }

        private async Task InitDurableAsync()
        {
            _printDevice = DeviceCredentialStore.Load();
            _durableClient = new DurablePrintClient(Setting.ServerURL, Setting.PrintJobsAPI,
                () => auth.Token, () => auth.BranchPrintingCode, () => _printDevice);
            if (_printDevice == null && Setting.PromptForPairingCode)
                await PairDeviceAsync();
            _durableQueue = new DurablePrintQueue(DurablePrintQueue.DefaultPath(),
                DeviceCredentialStore.ProtectText, DeviceCredentialStore.UnprotectText,
                (source, message) => { logs.Add(new LogEx(source, message, DateTime.Now)); AgentLog.Write(source, message); },
                allowMissingPrintAttemptId: !Setting.RequirePaperStartedAck);
            _durableCoordinator = new DurablePrintCoordinator(_durableQueue, _durableClient,
                ExecuteDurableJobAsync, SendDurableWhatsAppAsync,
                CompositeLogSink.Create(
                    (source, message) => logs.Add(new LogEx(source, message, DateTime.Now)),
                    AgentLog.Write),
                serverClock: _serverClock,
                requirePaperStartedAck: Setting.RequirePaperStartedAck,
                claimRejected: reason => this.Invoke(() =>
                {
                    var message = "Claimed print job rejected locally (" + reason +
                        "); rejectedClaims=" + _durableCoordinator.RejectedClaimCount;
                    ChangeLabelInfo(statusLb, message);
                    if (_trayIcon != null)
                        _trayIcon.Text = "RestoHub Printing Agent - claim rejected";
                }));
            if (!Setting.RequirePaperStartedAck)
            {
                var warning = "RequirePaperStartedAck=false: compatibility mode allows printAttemptId=null and will not send PaperStarted ACK; server has no mid-print fencing signal, N1 attempt reset is unavailable, and Ambiguous null-attempt jobs resolve only by Return-to-server or Mark-printed. Use only until backend supports PaperStarted/printAttemptId.";
                logs.Add(new LogEx("DurablePrint", warning, DateTime.Now));
                AgentLog.Write("DurablePrint", warning);
            }
            if (_durableQueue.IsCorrupt)
            {
                var message = "Local print queue is corrupt and quarantined; claim/printing are blocked. Open Print queue to recover.";
                logs.Add(new LogEx("DurableQueue", message + " " + _durableQueue.CorruptQuarantinePath, DateTime.Now));
                this.Invoke(() => { ChangeLabelInfo(statusLb, message); MessageBox.Show(message); });
            }
            NotifyAmbiguousIfNeeded();
        }

        private void NotifyAmbiguousIfNeeded()
        {
            if (_durableQueue == null) return;
            var ambiguous = _durableQueue.AmbiguousJobIds();
            if (!_ambiguousSignal.ShouldNotify(ambiguous)) return;
            var message = ambiguous.Count + " Ambiguous print job(s) need an operator decision. Open Print queue.";
            logs.Add(new LogEx("DurableQueue", message, DateTime.Now));
            AgentLog.Write("DurableQueue", message);
            this.Invoke(() =>
            {
                ChangeLabelInfo(statusLb, message);
                if (_trayIcon != null)
                {
                    _trayIcon.Text = "RestoHub Printing Agent - " + ambiguous.Count + " Ambiguous";
                    _trayIcon.ShowBalloonTip(10000, "Ambiguous print jobs", message, ToolTipIcon.Warning);
                }
            });
        }

        private async Task<bool> PairDeviceAsync()
        {
            try
            {
            string code = null;
            this.Invoke(() =>
            {
                using (var prompt = new PairingPromptForm())
                    if (prompt.ShowDialog(this) == DialogResult.OK) code = prompt.PairingCode;
            });
            if (string.IsNullOrWhiteSpace(code)) return false;
            var paired = await _durableClient.PairAsync(code, Environment.MachineName, CancellationToken.None);
            if (paired?.ServerTimeUtc.HasValue == true)
                _serverClock.Update(paired.ServerTimeUtc.Value, DateTime.UtcNow);
            // Re-pair replaces the DPAPI credential; the local queue is untouched.
            DeviceCredentialStore.Save(paired);
            _printDevice = DeviceCredentialStore.Load();
            logs.Add(new LogEx("Pairing", "Print device paired for branch " + paired.BranchId, DateTime.Now));
            return true;
            }
            catch (Exception ex)
            {
                logs.Add(new LogEx("Pairing", ex.Message, DateTime.Now));
                AgentLog.Write("Pairing", ex.Message);
                this.Invoke(() => ChangeLabelInfo(statusLb, "Pairing failed: " + ex.Message));
                return false;
            }
        }

        private async Task<TimeSpan> HandleUnauthorizedAsync(string context, bool manual = false)
        {
            var delay = _authRecovery.RecordUnauthorized();
            logs.Add(new LogEx(context,
                "401: session expired or device revoked; queue preserved, retry in " +
                delay.TotalSeconds + "s.", DateTime.Now));
            this.Invoke(() => ChangeLabelInfo(statusLb,
                "Session expired or device revoked. Re-login/re-pair required."));
            if (!_authRecovery.ShouldPrompt(DateTime.UtcNow, manual))
            {
                logs.Add(new LogEx(context,
                    "401 prompt suppressed by cooldown; use tray Re-login / re-pair.", DateTime.Now));
                return delay;
            }
            if (Interlocked.Exchange(ref _authPromptOpen, 1) == 1) return delay;
            try
            {
                var recovered = false;
                this.Invoke(() =>
                {
                    using (var login = new Login()) login.ShowDialog(this);
                    usernameLb.Text = auth.UserName;
                });
                if (auth.IsAuth) recovered = true;
                var repair = DialogResult.No;
                this.Invoke(() => repair = MessageBox.Show(this,
                    "Re-pair this print device now? The local queue will be preserved.",
                    "Device recovery", MessageBoxButtons.YesNo, MessageBoxIcon.Question));
                if (repair == DialogResult.Yes && await PairDeviceAsync()) recovered = true;
                if (recovered)
                {
                    _authRecovery.RecordSuccess();
                    this.Invoke(() => ChangeLabelInfo(statusLb, "Authentication recovered."));
                    return TimeSpan.FromSeconds(1);
                }
            }
            catch (Exception ex) { logs.Add(new LogEx("AuthRecovery", ex.Message, DateTime.Now)); }
            finally
            {
                Interlocked.Exchange(ref _authPromptOpen, 0);
                if (_authRecovery.RecoveryNeeded)
                    _authRecovery.RecordPromptDismissed(DateTime.UtcNow);
            }
            return delay;
        }

        private async Task DurablePollLoopAsync(CancellationToken token)
        {
            var seconds = Math.Max(5, Math.Min(120, Setting.DurablePollSeconds <= 0 ? 15 : Setting.DurablePollSeconds));
            while (!token.IsCancellationRequested)
            {
                TimeSpan delay;
                try
                {
                    delay = await DurablePollRunner.RunOnceAsync(
                        async () => { await ReconcileDurableAsync("Poll"); NotifyAmbiguousIfNeeded(); },
                        () => HandleUnauthorizedAsync("Poll"),
                        ex => { logs.Add(new LogEx("Poll", ex.Message, DateTime.Now)); AgentLog.Write("Poll", ex.Message); },
                        () => _authRecovery.RecordSuccess(),
                        TimeSpan.FromSeconds(seconds), token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                try { await Task.Delay(delay, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            }
        }

        private async Task DurableHeartbeatLoopAsync(CancellationToken token)
        {
            // Independent of reconcile/print gate: a hung printer must not
            // make the server think this agent is dead. A transient
            // HttpClient timeout is logged and the loop continues; only
            // the agent stop token ends it.
            var seconds = Math.Max(5, Math.Min(60, Setting.DurablePollSeconds <= 0 ? 15 : Setting.DurablePollSeconds));
            while (!token.IsCancellationRequested)
            {
                TimeSpan delay;
                try
                {
                    delay = await DurableHeartbeatRunner.RunOnceAsync(
                        async () =>
                        {
                            var heartbeat = await _durableClient.HeartbeatAsync(
                                _printerStatuses.Snapshot(), token);
                            if (heartbeat != null)
                                _serverClock.Update(heartbeat.ServerTimeUtc, DateTime.UtcNow);
                        },
                        () => HandleUnauthorizedAsync("Heartbeat"),
                        ex =>
                        {
                            logs.Add(new LogEx("Heartbeat", ex.Message, DateTime.Now));
                            AgentLog.Write("Heartbeat", ex.Message);
                        },
                        TimeSpan.FromSeconds(seconds), token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                try { await Task.Delay(delay, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            }
        }

        private async Task ReconcileDurableAsync(string context)
        {
            if (_durableCoordinator == null) return;
            try { await _durableCoordinator.ReconcileAsync(_cts?.Token ?? CancellationToken.None); }
            catch (DurablePrintApiException ex) when (ex.IsUnauthorized)
            {
                if (context == "Poll") throw;
                await HandleUnauthorizedAsync(context);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { logs.Add(new LogEx(context, ex.Message, DateTime.Now)); AgentLog.Write(context, ex.Message); }
        }

        private async Task<List<PrintRecord>> FetchPrintRecordsAsync(int orderId)
        {
            var url = $"{Setting.ServerURL}{Setting.GetOrderRecipeAPI}/{orderId}";
            var apiRes = JsonConvert.DeserializeObject<PrintResult>(await HttpHelper.Get(url, auth.Token));
            if (apiRes?.Header?.Success != true)
                throw new InvalidOperationException(apiRes?.Header?.Message ?? "GetOrderRDLC failed");
            return apiRes.Data ?? new List<PrintRecord>();
        }

        private static List<PrintRecord> SelectDurableRecords(List<PrintRecord> records, LocalPrintJob local)
        {
            if (!local.Job.PrinterId.HasValue) return records;
            return records.Where(r => r.Printer?.Id == local.Job.PrinterId.Value).ToList();
        }

        private async Task<DurableExecutionResult> ExecuteDurableJobAsync(LocalPrintJob local, DurableExecutionContext context)
        {
            var records = SelectDurableRecords(await FetchPrintRecordsAsync(local.Job.OrderId), local);
            if (records.Count == 0)
                return DurableExecutionResult.Failed("No print record matches job printer " + local.Job.PrinterId);
            var whatsAppPending = false;
            var recordKeys = DurableRecordKeys.ForRecords(local,
                records.Select(record => new DurableRecordDescriptor
                {
                    PrinterKey = record.Printer.Id?.ToString() ?? record.Printer.IPAddress,
                    IsDefault = record.Printer.IsDefault == true,
                    OrderId = local.Job.OrderId,
                    ItemIds = record.PrintData.OrderItems?.Select(x => x.Id).ToList()
                }));
            for (var recordIndex = 0; recordIndex < records.Count; recordIndex++)
            {
                var record = records[recordIndex];
                var recordKey = recordKeys[recordIndex];
                if (_durableQueue.IsRecordCompleted(local.Job.Id, recordKey))
                {
                    if (record.Printer.IsDefault == true && !string.IsNullOrEmpty(record.PrintData.CustomerPhone))
                        whatsAppPending = true;
                    continue;
                }
                if (record.Printer.IsDefault != true)
                    record.PrintData.OrderItems = record.PrintData.OrderItems.Where(x => x.IsPrinted == false).ToList();
                if (record.PrintData.IsSelfOrder == true)
                {
                    whatsAppPending = record.Printer.IsDefault == true &&
                        !string.IsNullOrEmpty(record.PrintData.CustomerPhone);
                    _durableQueue.MarkRecordCompleted(local.Job.Id, recordKey, DateTime.UtcNow);
                    continue;
                }
                var outcome = await SendToPrinterOutcome(record, 1, scheduleRetry: false, local.Job, context);
                var printed = outcome == NetworkPrintOutcome.Printed;
                _printerStatuses.Set(record.Printer.Id?.ToString() ?? record.Printer.IPAddress,
                    printed ? "SocketAccepted" : "OfflineOrFailed");
                await MarkAsPrinted(local.Job.OrderId, printed, record.Printer.Name ?? record.Printer.IPAddress);
                if (outcome == NetworkPrintOutcome.AmbiguousAfterPaper)
                    return DurableExecutionResult.Ambiguous(
                        "Paper may have started before socket failure: " + record.Printer.IPAddress);
                if (!printed)
                    return DurableExecutionResult.Failed("Printer offline before paper started: " + record.Printer.IPAddress);
                await SetPrintedOrderItems(record);
                _durableQueue.MarkRecordCompleted(local.Job.Id, recordKey, DateTime.UtcNow);
                if (record.Printer.IsDefault == true && !string.IsNullOrEmpty(record.PrintData.CustomerPhone))
                    whatsAppPending = true;
            }
            return DurableExecutionResult.Printed(whatsAppPending);
        }

        private async Task<bool> SendDurableWhatsAppAsync(LocalPrintJob local, CancellationToken ct)
        {
            var records = SelectDurableRecords(await FetchPrintRecordsAsync(local.Job.OrderId), local);
            var record = records.FirstOrDefault(r => r.Printer.IsDefault == true);
            if (record == null || string.IsNullOrEmpty(record.PrintData.CustomerPhone)) return true;
            var logo = await GetLogoAsync(local.Job, record);
            if (logo == null) return false;
            var report = GenerateReport(record, logo);
            var pdf = report.Render("PDF", GetReportSize(record));
            local.WhatsAppIdempotencyKey = _durableQueue.EnsureWhatsAppIdempotencyKey(
                local.Job.Id, DateTime.UtcNow, record.PrintData.CustomerPhone);
            var sent = await SendWhatsAppMessage(pdf, new[] { record.PrintData.CustomerPhone },
                "Order_" + record.PrintData.SerialNo, local.WhatsAppIdempotencyKey);
            await MarkAsSended(record.PrintData.Id, sent, record.PrintData.CustomerPhone);
            return sent;
        }

        private async Task<byte[]> GetLogoAsync(DurablePrintJob job, PrintRecord record)
        {
            var url = record.PrintData.LogoUrl;
            if (string.IsNullOrWhiteSpace(url)) return null;
            var key = (job?.CompanyId ?? 0) + "|" + (job?.BranchId ?? record.Printer.BranchId ?? 0) + "|" + url;
            return await _logoCache.GetOrAddAsync(key, async () =>
            {
                using (var http = new HttpClient())
                    return await http.GetByteArrayAsync(url);
            });
        }

        private async Task<bool> RegisterAsync(string context)
        {
            try
            {
                var result = await Connection.InvokeAsync<string>(
                    "Register",
                    auth.BranchPrintingCode);
                connected = true;
                if (Setting.DurableJobsEnabled)
                    _ = ReconcileDurableAsync(context);
                this.Invoke(() =>
                {
                    ChangeLabelInfo(statusLb, context == "Reconnect" ? "Reconnect - " + result : result);
                    status.Add(new LogEx(context, result, DateTime.Now));
                });
                return true;
            }
            catch (Exception ex)
            {
                connected = false;
                var message = AuthFailure.IsUnauthorized(ex)
                    ? "Session expired. Please login again."
                    : "Register failed: " + ex.Message;
                logs.Add(new LogEx(context, message, DateTime.Now));
                this.Invoke(() => ChangeLabelInfo(statusLb, message));
                return false;
            }
        }
        #endregion

        public static readonly Channel<(int orderId,int times)> _printChannel = Channel.CreateUnbounded<(int,int)>();
       // public static readonly HashSet<int> _FailedPrintOrders = [];
        public static readonly Channel<(PrintRecord order,int times)> _UnPrintChannel = Channel.CreateUnbounded<(PrintRecord, int)>();

        private CancellationTokenSource _cts = new CancellationTokenSource();

        //  public bool PausePrinting { get; set; }
        async Task StartPrintingWorker(CancellationToken token)
        {
            if (!DurableModePolicy.ShouldRunLegacyWorkers(Setting.DurableJobsEnabled)) return;
            while (await _printChannel.Reader.WaitToReadAsync(token))
            {
                while (_printChannel.Reader.TryRead(out var order))
                {
                    while (PausePrinting)
                        await Task.Delay(1000, token);

                    await PrintOrderAsync(order.orderId,order.times);
                    await Task.Delay(3000, token);
                }
            }
        }

        async Task StartUnPrintingWorker(CancellationToken token)
        {
            if (!DurableModePolicy.ShouldRunLegacyWorkers(Setting.DurableJobsEnabled)) return;
            while (await _UnPrintChannel.Reader.WaitToReadAsync(token))
            {
                while (_UnPrintChannel.Reader.TryRead(out var order))
                {
                    while (PausePrinting)
                        await Task.Delay(1000, token);

                    ChangeGridData(dgv1,$"Retry Printing {order.times}",order.order.PrintData.Id.ToString(),order.order.Printer.Name?? order.order.Printer.IPAddress, DateTime.Now.ToString(),Color.LightBlue);
                    var success = await SendToPrinter(order.order, order.times);
                    await MarkAsPrinted(order.order.PrintData.Id, success, order.order.Printer.Name ?? order.order.Printer.IPAddress);
                    if (success)
                    {
                        await SetPrintedOrderItems(order.order);
                        await SendWhatsAppForJobAsync(order.order);
                    }
                    await Task.Delay(3000, token);
                }
            }
        }

        private async Task PrintOrderAsync(int orderId,int times)
        {
            if(times > 5)
            {
                logs.Add(new LogEx($"PrintOrderAsync", $" Order #{orderId} Failed after 5 attempts", DateTime.Now));
                FailedPrints.Add(new FailedPrint( orderId,"Failed Get From Api",DateTime.Now));
                return;
            }
            try
            {
                var url =
                    $"{Setting.ServerURL}{Setting.GetOrderRecipeAPI}/{orderId}";

                var responseJson =
                    await HttpHelper.Get(url, auth.Token);

                var apiRes =
                    JsonConvert.DeserializeObject<PrintResult>(responseJson);

                if (apiRes?.Header?.Success != true)
                {
                    logs.Add(new LogEx("PrintOrderAsync", apiRes?.Header?.Message, DateTime.Now));
                    await _printChannel.Writer.WriteAsync((orderId, ++times));
                    return;
                }

                foreach (var job in apiRes.Data)
                {
                    //await Task.Run(async () =>
                    //{
                        if (job.Printer.IsDefault != true)
                            job.PrintData.OrderItems = job.PrintData.OrderItems.Where(x => x.IsPrinted == false).ToList();

                        var SuccessPrinted = await SendToPrinter(job, times);
                        await MarkAsPrinted(orderId, SuccessPrinted, job.Printer.Name ?? job.Printer.IPAddress);

                        if (SuccessPrinted)
                            await SetPrintedOrderItems(job);

                    // Do not tell the customer the receipt is ready when physical printing failed.
                    // Self-order intentionally skips physical printing, so its digital receipt may still be sent.
                    if (SuccessPrinted || job.PrintData.IsSelfOrder == true)
                        await SendWhatsAppForJobAsync(job);
                    //});
                    await Task.Delay(100);
                }

            }
            catch (Exception ex)
            {
                await _printChannel.Writer.WriteAsync((orderId, ++times));
                logs.Add(new LogEx("PrintOrderAsync", ex + "", DateTime.Now));
            }
        }
        private async Task SendWhatsAppForJobAsync(PrintRecord job)
        {
            if (job.Printer.IsDefault != true || string.IsNullOrEmpty(job.PrintData.CustomerPhone))
                return;

            var logo = await GetLogoAsync(null, job);
            if (logo == null) return;
            var report = GenerateReport(job, logo);
            var pdf = report.Render("PDF", GetReportSize(job));
            var sent = await SendWhatsAppMessage(pdf, new[] { job.PrintData.CustomerPhone }, "Order_" + job.PrintData.SerialNo);
            await MarkAsSended(job.PrintData.Id, sent, job.PrintData.CustomerPhone);
        }

        private async Task<bool> SendToPrinter(PrintRecord job,int times, bool scheduleRetry = true, DurablePrintJob durableJob = null) =>
            await SendToPrinterOutcome(job, times, scheduleRetry, durableJob, null) ==
                NetworkPrintOutcome.Printed;

        private async Task<NetworkPrintOutcome> SendToPrinterOutcome(PrintRecord job,int times,
            bool scheduleRetry, DurablePrintJob durableJob, DurableExecutionContext context)
        {
            try
            {
                var logo = await GetLogoAsync(durableJob, job);
                if (job.PrintData.IsSelfOrder == true)
                    return NetworkPrintOutcome.FailedBeforePaper;
                var deviceInfo = GetReportSize(job);
                var report = GenerateReport(job, logo);
                using (var printer = new NetworkRDLCPrinter(job.Printer.IPAddress, int.Parse(job.Printer.Port), deviceInfo))
                {
                    var outcome = await printer.PrintAsync(report,
                        context?.CancellationToken ?? CancellationToken.None,
                        context?.MarkPaperStarted,
                        TimeSpan.FromSeconds(Math.Max(1, Math.Min(120,
                            Setting.PrinterWriteTimeoutSeconds <= 0 ? 15 : Setting.PrinterWriteTimeoutSeconds))),
                        TimeSpan.FromSeconds(Math.Max(1, Math.Min(30,
                            Setting.PrinterConnectTimeoutSeconds <= 0 ? 3 : Setting.PrinterConnectTimeoutSeconds))));
                    if (outcome == NetworkPrintOutcome.FailedBeforePaper && scheduleRetry)
                        SchedulePrinterRetry(job, times, "Printer offline before paper started");
                    if (outcome == NetworkPrintOutcome.AmbiguousAfterPaper)
                    {
                        logs.Add(new LogEx("SendToPrinter",
                            "Ambiguous partial print; automatic retry suppressed for order #" + job.PrintData.Id,
                            DateTime.Now));
                        if (scheduleRetry)
                            FailedPrints.Add(new FailedPrint(job.PrintData.Id,
                                "Ambiguous partial print; manual reconciliation required", DateTime.Now));
                    }
                    return outcome;
                }
            }
            catch (Exception ex)
            {
                logs.Add(new LogEx("SendToPrinter", ex.Message, DateTime.Now));
                // Exceptions before the network writer are pre-paper; the
                // writer itself converts post-marker failures to Ambiguous.
                if (scheduleRetry) SchedulePrinterRetry(job, times, ex.Message);
                return NetworkPrintOutcome.FailedBeforePaper;
            }
        }

        private static void SchedulePrinterRetry(PrintRecord job, int times, string reason)
        {
            if (!RetryPolicy.ShouldRetry(times))
            {
                logs.Add(new LogEx("SendToPrinter", $"Order #{job.PrintData.Id} failed after {RetryPolicy.MaxAttempts} attempts: {reason}", DateTime.Now));
                FailedPrints.Add(new FailedPrint(job.PrintData.Id, $"Failed From Printer {job.Printer.IPAddress}: {reason}", DateTime.Now));
                return;
            }

            var nextAttempt = times + 1;
            var delay = RetryPolicy.DelayForAttempt(times);
            logs.Add(new LogEx("SendToPrinter", $"Order #{job.PrintData.Id} retry {nextAttempt} in {delay.TotalSeconds:0}s: {reason}", DateTime.Now));
            _ = Task.Run(async () =>
            {
                await Task.Delay(delay);
                await _UnPrintChannel.Writer.WriteAsync((job, nextAttempt));
            });
        }

        private static void SavePdfFile(string deviceInfo, LocalReport report)
        {
            byte[] pdf = report.Render("PDF", deviceInfo);
            File.WriteAllBytes($"order_{Guid.NewGuid()}.pdf", pdf);
        }

        private static string ResolveReportPath(string fileName)
        {
            var packaged = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RDLC", fileName);
            return File.Exists(packaged) ? packaged : fileName;
        }

        private static string GetReportSize(PrintRecord job)
        {
            var pageHieght = job.Printer.IsDefault == true ? 6 : 3;
            var deviceInfo = @$"
            <DeviceInfo>
                <OutputFormat>EMF</OutputFormat>
                <PageWidth>3.15in</PageWidth>
                <PageHeight>{pageHieght + (job.PrintData.OrderItems.Count) / 2.5}in</PageHeight>
                <MarginTop>0.0in</MarginTop>
                <MarginBottom>0.0in</MarginBottom>
                <MarginLeft>0.0in</MarginLeft>
                <MarginRight>0.0in</MarginRight>
            </DeviceInfo>";
            return deviceInfo;
        }

        private static LocalReport GenerateReport(PrintRecord job, byte[] logoBytes)
        {
            LocalReport report = new LocalReport();
            if (job.Printer.IsDefault == true)
            {
                if (job.PrintData.OrderType == "DineIn")
                    report.ReportPath = ResolveReportPath("DineInReceipt.rdlc");
                else if (job.PrintData.OrderType == "DriveThru")
                    report.ReportPath = ResolveReportPath("DriveThruReceipt.rdlc");
                else
                    report.ReportPath = ResolveReportPath("OrderReceipt.rdlc");
            }
            else
            {
                report.ReportPath = ResolveReportPath("SubOrderReceipt.rdlc");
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
                new ReportDataSource("DataSet1", job.PrintData.OrderItems));
            return report;    
        }

        private async Task MarkAsPrinted(int orderId, bool SuccessPrinted, string printer)
        {
            if (SuccessPrinted)
                ChangeGridData(dgv1,
                            "Printed",
                            orderId.ToString(), printer,
                            DateTime.Now.ToString(),
                            Color.LightGreen);
            else
                ChangeGridData(dgv1,
                        "Print Failed",
                        orderId.ToString(), printer,
                        DateTime.Now.ToString(),
                        Color.LightPink);

            await Task.CompletedTask;
        }

        private async Task MarkAsSended(int orderId, bool SuccessSend,string phone)
        {
            if (SuccessSend)
                ChangeGridData(dgv1, $"WhatsApp Sent", orderId.ToString(),phone, DateTime.Now.ToString(), Color.LightGreen);
            else
                ChangeGridData(dgv1, $"WhatsApp Failed", orderId.ToString(),phone, DateTime.Now.ToString(), Color.LightPink);

            await Task.CompletedTask;
        }

        public async Task Stop()
        {
            connected = false;
            var loopsExited = _initGate.BeginStop();
            if (_cts != null)
                _cts.Cancel();
            if (Connection != null)
                await Connection.DisposeAsync();
            // Do not report stopped (or allow a fresh Start to be ignored)
            // while poll/heartbeat/worker loops are still unwinding.
            await loopsExited;
            ChangeLabelInfo(statusLb, "Agent stopped.");
        }

        public static async Task<bool> SendWhatsAppMessage(byte[] pdf, string[] numbers,string orderNo, string idempotencyKey = null)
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
                if (!string.IsNullOrWhiteSpace(idempotencyKey))
                    form.Add(new StringContent(idempotencyKey), "IdempotencyKey");

                var responseJson = await HttpHelper.Post($"{Setting.ServerURL}{Setting.WhatsAppSendDocumentAPI}", form, auth.Token, idempotencyKey);

                return JsonConvert.DeserializeObject<bool>(responseJson);
            }
            catch(Exception ex)
            {
                Main.logs.Add(new LogEx("SendWhatsAppMessage", ex + "", DateTime.Now));
                return false;
            }
         }

        public static async Task<bool> SetPrintedOrderItems(PrintRecord printRecord)
        {
            try
            {
                var responseJson = await HttpHelper.Post($"{Setting.ServerURL}{Setting.UpdateOrderPrintingStatusAPI}", printRecord.PrintData, auth.Token);
                var apiRes = JsonConvert.DeserializeObject<PrintResult>(responseJson);
                return apiRes?.Header?.Success ?? false;
            }
            catch (Exception ex)
            {
                Main.logs.Add(new LogEx("SetPrintedOrderItems", ex + "", DateTime.Now));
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
            Application.Exit();
            Environment.Exit(1);
        }

        // [Obsolete]
        private async void BtnStart_Click(object sender, EventArgs e)
        {
            await SafeAsync.RunAsync(async () =>
            {
                btnStart.Enabled = false;
                btnPause.Enabled = true;
                connected = false;
                await InitSignalR();
                if (!connected)
                {
                    btnStart.Enabled = true;
                    btnPause.Enabled = false;
                }
            }, ex => logs.Add(new LogEx("Start", ex.Message, DateTime.Now)));
        }


        public static void GetSavedSettings()
        {
            try
            {

                var packagedPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AppSettings.json");
                var legacyPath = Path.Combine(Environment.CurrentDirectory, "AppSettings.json");
                var settingsPath = File.Exists(packagedPath) ? packagedPath : legacyPath;

                if (File.Exists(settingsPath))
                {
                    Setting = JsonConvert.DeserializeObject<Setting>(File.ReadAllText(settingsPath));
                    var errors = SettingsValidator.Validate(Setting);
                    foreach (var error in errors)
                    {
                        logs.Add(new LogEx("Settings", error, DateTime.Now));
                        AgentLog.Write("Settings", error);
                    }
                    if (errors.Count > 0)
                        MessageBox.Show("Configuration needs attention:\n" + string.Join("\n", errors));
                }
                else
                {
                    MessageBox.Show("AppSettings.json Not Found");
                }

            }
            catch (Exception ex)
            {
                logs.Add(new LogEx("GetSavedSettings", ex + "", DateTime.Now));
                MessageBox.Show(ex + "");
            }
        }


        #endregion


        private void Main_Load(object sender, EventArgs e)
        {
            GetSavedSettings();
            ApplyAutoStart();
            InitTrayIcon();
            AgentLog.Write("Agent", "Started. DurableJobsEnabled=" + Setting.DurableJobsEnabled);


            Login lgn = new Login();
            lgn.ShowDialog();

            if (!auth.IsAuth)
            {
                btnStart.Enabled = false;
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

        private void InitTrayIcon()
        {
            try
            {
                _trayIcon = new NotifyIcon
                {
                    Icon = Icon,
                    Text = "RestoHub Printing Agent",
                    Visible = true
                };
                var menu = new ContextMenuStrip();
                menu.Items.Add("Show", null, (s, e) => { Show(); WindowState = FormWindowState.Normal; Activate(); });
                menu.Items.Add("Print queue", null, async (s, e) => await SafeAsync.RunAsync(ShowDurableQueueAsync, ex => logs.Add(new LogEx("PrintQueue", ex.Message, DateTime.Now))));
                menu.Items.Add("Re-login / re-pair", null, async (s, e) => await SafeAsync.RunAsync(() => HandleUnauthorizedAsync("Manual", manual: true), ex => logs.Add(new LogEx("AuthRecovery", ex.Message, DateTime.Now))));
                menu.Items.Add("Exit", null, (s, e) => { _trayIcon.Visible = false; Application.Exit(); });
                _trayIcon.ContextMenuStrip = menu;
                _trayIcon.DoubleClick += (s, e) => { Show(); WindowState = FormWindowState.Normal; Activate(); };
            }
            catch (Exception ex) { AgentLog.Write("Tray", ex.Message); }
        }

        private void ApplyAutoStart()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    "Software\\Microsoft\\Windows\\CurrentVersion\\Run", true))
                {
                    if (key == null) return;
                    if (Setting.AutoStart)
                        key.SetValue("RestoHubPrintingAgent", "\"" + Application.ExecutablePath + "\"");
                    else
                        key.DeleteValue("RestoHubPrintingAgent", false);
                }
            }
            catch (Exception ex) { AgentLog.Write("AutoStart", ex.Message); }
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
            await SafeAsync.RunAsync(async () =>
            {
            StopPrinting = true;
            btnStart.Enabled = false;
            btnStop.Enabled = false;
            btnPause.Visible = true;
            btnPause.Enabled = false;
            btnContinue.Visible = false;
            connected = false;
            try { await Stop(); }
            finally
            {
                btnStart.Enabled = true;
                btnStop.Enabled = true;
            }
            }, ex => logs.Add(new LogEx("Stop", ex.Message, DateTime.Now)));
        }

        private void btnContinue_Click(object sender, EventArgs e)
        {
            btnPause.Visible = true;
            btnContinue.Visible = false;
            PausePrinting = false;
        }

        private void btnPause_Click(object sender, EventArgs e)
        {
            btnContinue.Visible = true;
            btnPause.Visible = false;
            PausePrinting = true;
        }

        private async void button1_Click(object sender, EventArgs e)
        {
            if (Setting.DurableJobsEnabled)
            {
                await SafeAsync.RunAsync(ShowDurableQueueAsync,
                    ex => logs.Add(new LogEx("PrintQueue", ex.Message, DateTime.Now)));
                return;
            }
            PrintTest printTest = new PrintTest();
            printTest.ShowDialog();
        }

        private async Task ShowDurableQueueAsync()
        {
            try
            {
                if (_durableCoordinator == null) await InitDurableAsync();
                using (var form = new DurableQueueForm(_durableQueue, _durableCoordinator))
                    form.ShowDialog(this);
            }
            catch (Exception ex)
            {
                logs.Add(new LogEx("PrintQueue", ex.Message, DateTime.Now));
                AgentLog.Write("PrintQueue", ex.Message);
                ChangeLabelInfo(statusLb, "Print queue failed: " + ex.Message);
                MessageBox.Show(this, ex.Message, "Print queue");
            }
        }
    }
}