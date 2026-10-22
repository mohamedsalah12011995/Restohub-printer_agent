using System;
using System.Threading.Tasks;
using PrintingAgent.Printing;
using Xunit;

namespace PrintingAgent.Tests
{
    public sealed class PrintJobCoordinatorTests
    {
        private static PrintJobCoordinator CreateCoordinator(
            PrintJobStore store,
            FakePrintExecutor executor,
            FakeStatusClient statusClient,
            FakeObserver observer)
        {
            return new PrintJobCoordinator(
                store,
                executor,
                statusClient,
                observer,
                log: _ => { },
                utcNow: () => TestData.Now,
                idleDelay: TimeSpan.FromMilliseconds(10));
        }

        [Fact]
        public async Task OfflinePrint_SucceedsWithoutBackend_AndRetriesStatusWithoutReprinting()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var logo = new byte[] { 9, 8, 7 };
            var job = store.Accept(
                200,
                new[] { TestData.CreateRecord(orderId: 200) },
                logo,
                "agent-1",
                TestData.Now);

            var executor = new FakePrintExecutor { Succeed = true };
            var statusClient = new FakeStatusClient { Succeed = false };
            var observer = new FakeObserver();
            var coordinator = CreateCoordinator(store, executor, statusClient, observer);

            var worked = await coordinator.ProcessDueAsync(TestData.Now);

            Assert.True(worked);
            Assert.Single(executor.Calls);
            Assert.Equal(logo, executor.Logos[0]);
            Assert.Equal(1, statusClient.Calls);
            Assert.Equal(1, observer.Succeeded);

            var record = Assert.Single(Assert.Single(store.GetAll()).Records);
            Assert.Equal(PrintRecordState.Printed, record.State);
            Assert.False(record.StatusSynced);
            Assert.True(record.NotificationAttempted);

            var workedTooEarly = await coordinator.ProcessDueAsync(TestData.Now.AddSeconds(1));

            Assert.False(workedTooEarly);
            Assert.Single(executor.Calls);
            Assert.Equal(1, statusClient.Calls);
            Assert.Equal(1, observer.Succeeded);

            statusClient.Succeed = true;
            var syncTime = TestData.Now
                .Add(PrintRetryPolicy.GetSyncDelay(1))
                .AddSeconds(1);

            await coordinator.ProcessDueAsync(syncTime);

            Assert.Single(executor.Calls);
            Assert.Equal(2, statusClient.Calls);
            Assert.Empty(store.GetAll());
        }

        [Fact]
        public async Task StatusSyncFailure_DoesNotStarveALaterDueRecord()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var first = store.Accept(
                220,
                new[] { TestData.CreateRecord(orderId: 220) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);
            var second = store.Accept(
                221,
                new[] { TestData.CreateRecord(orderId: 221) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            store.MarkPrinting(first.JobId, first.Records[0].RecordId, TestData.Now);
            store.MarkPrinted(first.JobId, first.Records[0].RecordId, TestData.Now);
            store.MarkPrinting(second.JobId, second.Records[0].RecordId, TestData.Now.AddSeconds(1));
            store.MarkPrinted(second.JobId, second.Records[0].RecordId, TestData.Now.AddSeconds(1));

            var statusClient = new FakeStatusClient
            {
                // The first record's backend update fails permanently; the later one
                // is healthy. The healthy record must still be synced.
                Responder = printData => printData.SerialNo != "S220"
            };
            var observer = new FakeObserver();
            var coordinator = CreateCoordinator(
                store,
                new FakePrintExecutor(),
                statusClient,
                observer);

            await coordinator.ProcessDueAsync(TestData.Now.AddSeconds(2));

            Assert.Equal(1, statusClient.Calls);
            Assert.Equal(2, store.GetAll().Count);

            await coordinator.ProcessDueAsync(TestData.Now.AddSeconds(18));

            Assert.Equal(3, statusClient.Calls);
            var remaining = Assert.Single(store.GetAll());
            Assert.Equal(220, remaining.OrderId);
        }

        [Fact]
        public async Task PrinterFailure_RetriesWithBackoff_ThenPrints()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var job = store.Accept(
                201,
                new[] { TestData.CreateRecord(orderId: 201) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var executor = new FakePrintExecutor { Succeed = false };
            var statusClient = new FakeStatusClient();
            var observer = new FakeObserver();
            var coordinator = CreateCoordinator(store, executor, statusClient, observer);

            await coordinator.ProcessDueAsync(TestData.Now);

            var record = job.Records[0];
            Assert.Equal(PrintRecordState.Pending, record.State);
            Assert.Equal(1, record.PrintAttempts);
            Assert.Equal(
                TestData.Now.Add(PrintRetryPolicy.GetPrintDelay(1)),
                record.NextPrintAttemptAtUtc);
            Assert.Equal(1, observer.Failed);
            Assert.False(observer.LastFailureWasFinal);

            await coordinator.ProcessDueAsync(TestData.Now.AddSeconds(1));
            Assert.Single(executor.Calls);

            executor.Succeed = true;
            await coordinator.ProcessDueAsync(record.NextPrintAttemptAtUtc.Value.AddSeconds(1));

            Assert.Equal(2, executor.Calls.Count);
            Assert.Equal(PrintRecordState.Printed, record.State);
            Assert.Empty(store.GetAll());
        }

        [Fact]
        public async Task PrinterException_IsTreatedAsRetryableFailure()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var job = store.Accept(
                202,
                new[] { TestData.CreateRecord(orderId: 202) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var executor = new FakePrintExecutor
            {
                Throw = new InvalidOperationException("printer is unreachable")
            };
            var observer = new FakeObserver();
            var coordinator = CreateCoordinator(
                store,
                executor,
                new FakeStatusClient(),
                observer);

            await coordinator.ProcessDueAsync(TestData.Now);

            var record = job.Records[0];
            Assert.Equal(PrintRecordState.Pending, record.State);
            Assert.Equal(1, record.PrintAttempts);
            Assert.Contains("printer is unreachable", record.LastPrintError);
            Assert.Equal(1, observer.Failed);
        }

        [Fact]
        public async Task MaxPrintAttempts_MarksRecordFailed_AndStopsRetrying()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 2);
            var job = store.Accept(
                203,
                new[] { TestData.CreateRecord(orderId: 203) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var executor = new FakePrintExecutor { Succeed = false };
            var observer = new FakeObserver();
            var coordinator = CreateCoordinator(
                store,
                executor,
                new FakeStatusClient(),
                observer);

            await coordinator.ProcessDueAsync(TestData.Now);
            await coordinator.ProcessDueAsync(TestData.Now.AddSeconds(6));

            var record = job.Records[0];
            Assert.Equal(PrintRecordState.Failed, record.State);
            Assert.Equal(2, record.PrintAttempts);
            Assert.Null(record.NextPrintAttemptAtUtc);
            Assert.Equal(2, observer.Failed);
            Assert.True(observer.LastFailureWasFinal);

            await coordinator.ProcessDueAsync(TestData.Now.AddHours(1));
            Assert.Equal(2, executor.Calls.Count);
        }

        [Fact]
        public async Task Restart_InterruptedPrint_BecomesAmbiguous_AndIsNotReprintedAutomatically()
        {
            using var temp = new TempDirectory();
            var now = DateTime.UtcNow;

            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var job = store.Accept(
                204,
                new[] { TestData.CreateRecord(orderId: 204, ipAddress: "127.0.0.2") },
                Array.Empty<byte>(),
                "agent-1",
                now);

            store.MarkPrinting(job.JobId, job.Records[0].RecordId, now);

            var recoveredStore = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var recoveredJob = Assert.Single(recoveredStore.GetAll());
            Assert.Equal(PrintRecordState.Ambiguous, recoveredJob.Records[0].State);

            var executor = new FakePrintExecutor { Succeed = true };
            var statusClient = new FakeStatusClient { Succeed = true };
            var observer = new FakeObserver();
            var coordinator = new PrintJobCoordinator(
                recoveredStore,
                executor,
                statusClient,
                observer,
                log: _ => { },
                utcNow: () => now);

            await coordinator.ProcessDueAsync(now.AddSeconds(1));

            Assert.Empty(executor.Calls);
            Assert.Equal(0, statusClient.Calls);
            Assert.Equal(1, observer.Ambiguous);
            Assert.Single(recoveredStore.GetAll());

            Assert.True(recoveredStore.MarkAmbiguousAsPrinted(
                204,
                recoveredJob.Records[0].DocumentKey,
                now.AddMinutes(1)));

            await coordinator.ProcessDueAsync(now.AddMinutes(1).AddSeconds(1));

            Assert.Empty(executor.Calls);
            Assert.Equal(1, statusClient.Calls);
            Assert.Empty(recoveredStore.GetAll());
        }

        [Fact]
        public async Task UnknownPrintOutcome_IsAmbiguous_AndRequiresExplicitResolution()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var job = store.Accept(
                209,
                new[] { TestData.CreateRecord(orderId: 209) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var executor = new FakePrintExecutor
            {
                Throw = new PrintOutcomeUnknownException("connection dropped after write started")
            };
            var statusClient = new FakeStatusClient();
            var observer = new FakeObserver();
            var coordinator = CreateCoordinator(store, executor, statusClient, observer);

            await coordinator.ProcessDueAsync(TestData.Now);

            Assert.Equal(PrintRecordState.Ambiguous, job.Records[0].State);
            Assert.Single(executor.Calls);
            Assert.Equal(0, statusClient.Calls);
            Assert.Equal(1, observer.Ambiguous);
            Assert.Single(store.GetAll());

            await coordinator.ProcessDueAsync(TestData.Now.AddDays(1));

            Assert.Single(executor.Calls);
            Assert.Equal(0, statusClient.Calls);
            Assert.Single(store.GetAll());
        }

        [Fact]
        public async Task Restart_DoesNotReprintPrintedJob_AndRetriesOnlyStatusSync()
        {
            using var temp = new TempDirectory();
            var now = DateTime.UtcNow;

            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var job = store.Accept(
                205,
                new[] { TestData.CreateRecord(orderId: 205) },
                Array.Empty<byte>(),
                "agent-1",
                now);

            var firstExecutor = new FakePrintExecutor { Succeed = true };
            var firstStatus = new FakeStatusClient { Succeed = false };
            var firstObserver = new FakeObserver();
            var firstCoordinator = new PrintJobCoordinator(
                store,
                firstExecutor,
                firstStatus,
                firstObserver,
                log: _ => { },
                utcNow: () => now);

            await firstCoordinator.ProcessDueAsync(now);

            Assert.Single(firstExecutor.Calls);
            Assert.Equal(PrintRecordState.Printed, job.Records[0].State);
            Assert.False(job.Records[0].StatusSynced);

            var recoveredStore = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var recoveredJob = Assert.Single(recoveredStore.GetAll());
            Assert.Equal(PrintRecordState.Printed, recoveredJob.Records[0].State);

            var secondExecutor = new FakePrintExecutor { Succeed = true };
            var secondStatus = new FakeStatusClient { Succeed = true };
            var secondObserver = new FakeObserver();
            var secondCoordinator = new PrintJobCoordinator(
                recoveredStore,
                secondExecutor,
                secondStatus,
                secondObserver,
                log: _ => { },
                utcNow: () => DateTime.UtcNow);

            await secondCoordinator.ProcessDueAsync(DateTime.UtcNow.AddMinutes(1));

            Assert.Empty(secondExecutor.Calls);
            Assert.Equal(1, secondStatus.Calls);
            Assert.Equal(0, secondObserver.Succeeded);
            Assert.Empty(recoveredStore.GetAll());
        }

        [Fact]
        public async Task StatusSyncExhaustion_DegradesToHourlyRetry_WithoutReprinting()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(
                temp.Path,
                maxPrintAttempts: 5,
                maxSyncAttempts: 1);

            var job = store.Accept(
                206,
                new[] { TestData.CreateRecord(orderId: 206) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var executor = new FakePrintExecutor { Succeed = true };
            var statusClient = new FakeStatusClient { Succeed = false };
            var observer = new FakeObserver();
            var coordinator = CreateCoordinator(store, executor, statusClient, observer);

            await coordinator.ProcessDueAsync(TestData.Now);

            Assert.Equal(PrintRecordState.Printed, job.Records[0].State);
            Assert.True(job.Records[0].SyncAbandoned);
            Assert.Equal(1, statusClient.Calls);
            Assert.Equal(
                TestData.Now.Add(PrintRetryPolicy.GetDegradedSyncDelay()),
                job.Records[0].NextSyncAttemptAtUtc);
            Assert.Single(store.GetAll());

            // The next attempt is due after the degraded interval, not immediately.
            await coordinator.ProcessDueAsync(TestData.Now.AddMinutes(30));
            Assert.Equal(1, statusClient.Calls);

            await coordinator.ProcessDueAsync(
                TestData.Now.Add(PrintRetryPolicy.GetDegradedSyncDelay()).AddSeconds(1));
            Assert.Equal(2, statusClient.Calls);
            Assert.Single(store.GetAll());

            statusClient.Succeed = true;
            await coordinator.ProcessDueAsync(
                TestData.Now
                    .Add(PrintRetryPolicy.GetDegradedSyncDelay())
                    .Add(PrintRetryPolicy.GetDegradedSyncDelay())
                    .AddSeconds(1));

            Assert.Equal(3, statusClient.Calls);
            Assert.Single(executor.Calls);
            Assert.Empty(store.GetAll());
        }

        [Fact]
        public async Task StatusSyncFailure_DoesNotBlockPrintingOtherJobs()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            store.Accept(
                210,
                new[] { TestData.CreateRecord(orderId: 210) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);
            store.Accept(
                211,
                new[] { TestData.CreateRecord(orderId: 211) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var executor = new FakePrintExecutor { Succeed = true };
            var statusClient = new FakeStatusClient { Succeed = false };
            var observer = new FakeObserver();
            var coordinator = CreateCoordinator(store, executor, statusClient, observer);

            await coordinator.ProcessDueAsync(TestData.Now);

            Assert.Equal(2, executor.Calls.Count);
            Assert.Equal(2, observer.Succeeded);
            Assert.Equal(1, statusClient.Calls);
            Assert.Equal(2, store.GetAll().Count);
            Assert.All(
                store.GetAll(),
                job => Assert.Equal(PrintRecordState.Printed, job.Records[0].State));

            statusClient.Succeed = true;
            await coordinator.ProcessDueAsync(
                TestData.Now.Add(PrintRetryPolicy.GetSyncDelay(1)).AddSeconds(1));

            Assert.Equal(2, executor.Calls.Count);
            Assert.Equal(3, statusClient.Calls);
            Assert.Empty(store.GetAll());
        }

        [Fact]
        public async Task PausedCoordinator_DoesNotPrint_UntilResumed()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path);
            var job = store.Accept(
                208,
                new[] { TestData.CreateRecord(orderId: 208) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var executor = new FakePrintExecutor();
            var paused = true;
            var coordinator = new PrintJobCoordinator(
                store,
                executor,
                new FakeStatusClient(),
                new FakeObserver(),
                log: _ => { },
                utcNow: () => TestData.Now,
                idleDelay: TimeSpan.FromMilliseconds(10),
                isPaused: () => paused);

            Assert.False(await coordinator.ProcessDueAsync(TestData.Now));
            Assert.Empty(executor.Calls);
            Assert.Equal(PrintRecordState.Pending, job.Records[0].State);

            paused = false;

            Assert.True(await coordinator.ProcessDueAsync(TestData.Now));
            Assert.Single(executor.Calls);
            Assert.Empty(store.GetAll());
        }

        [Fact]
        public async Task MultiplePrinters_OneFails_OnlyFailedPrinterIsRetried()
        {            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 5);

            var job = store.Accept(
                207,
                new[]
                {
                    TestData.CreateRecord(orderId: 207, printerId: 1, isDefault: true),
                    TestData.CreateRecord(orderId: 207, printerId: 2, isDefault: false)
                },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var executor = new FakePrintExecutor();
            executor.Results.Enqueue(true);
            executor.Results.Enqueue(false);

            var statusClient = new FakeStatusClient { Succeed = true };
            var observer = new FakeObserver();
            var coordinator = CreateCoordinator(store, executor, statusClient, observer);

            await coordinator.ProcessDueAsync(TestData.Now);

            var records = job.Records;
            Assert.Equal(PrintRecordState.Printed, records[0].State);
            Assert.True(records[0].StatusSynced);
            Assert.Equal(PrintRecordState.Pending, records[1].State);
            Assert.Equal(1, records[1].PrintAttempts);
            Assert.Equal(2, executor.Calls.Count);
            Assert.Equal(1, observer.Succeeded);
            Assert.Equal(1, observer.Failed);
            Assert.Single(store.GetAll());

            executor.Succeed = true;
            await coordinator.ProcessDueAsync(
                TestData.Now.Add(PrintRetryPolicy.GetPrintDelay(1)).AddSeconds(1));

            Assert.Equal(3, executor.Calls.Count);
            Assert.Equal(PrintRecordState.Printed, records[1].State);
            Assert.Empty(store.GetAll());
        }
        [Fact]
        public async Task PartialFailure_AfterRestart_ExplicitRetryDoesNotReprintSuccessfulDocument()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 1);

            var job = store.Accept(
                212,
                new[]
                {
                    TestData.CreateRecord(orderId: 212, printerId: 1, isDefault: true),
                    TestData.CreateRecord(orderId: 212, printerId: 2, isDefault: false)
                },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var executor = new FakePrintExecutor();
            executor.Results.Enqueue(true);
            executor.Results.Enqueue(false);

            var statusClient = new FakeStatusClient { Succeed = true };
            var observer = new FakeObserver();
            var coordinator = CreateCoordinator(store, executor, statusClient, observer);

            await coordinator.ProcessDueAsync(TestData.Now);

            Assert.Equal(PrintRecordState.Printed, job.Records[0].State);
            Assert.True(job.Records[0].StatusSynced);
            Assert.Equal(PrintRecordState.Failed, job.Records[1].State);
            Assert.Equal(2, executor.Calls.Count);
            Assert.Single(store.GetAll());

            var duplicate = store.Accept(
                212,
                new[]
                {
                    TestData.CreateRecord(orderId: 212, printerId: 1, isDefault: true),
                    TestData.CreateRecord(orderId: 212, printerId: 2, isDefault: false)
                },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            Assert.Null(duplicate);

            var recoveredStore = new PrintJobStore(temp.Path, maxPrintAttempts: 1);
            var recovered = Assert.Single(recoveredStore.GetAll());
            var recoveryObserver = new FakeObserver();
            var recoveryExecutor = new FakePrintExecutor();
            var recoveryCoordinator = CreateCoordinator(
                recoveredStore,
                recoveryExecutor,
                new FakeStatusClient { Succeed = true },
                recoveryObserver);

            await recoveryCoordinator.ProcessDueAsync(TestData.Now.AddSeconds(1));

            Assert.Empty(recoveryExecutor.Calls);
            Assert.Equal(1, recoveryObserver.Failed);
            Assert.True(recoveryObserver.LastFailureWasFinal);

            Assert.True(recoveredStore.RetryFailedDocument(
                212,
                recovered.Records[1].DocumentKey,
                TestData.Now.AddMinutes(1)));

            Assert.Equal(PrintRecordState.Printed, recovered.Records[0].State);
            Assert.Equal(PrintRecordState.Pending, recovered.Records[1].State);

            var retryExecutor = new FakePrintExecutor { Succeed = true };
            var retryStatus = new FakeStatusClient { Succeed = true };
            var retryObserver = new FakeObserver();
            var retryCoordinator = CreateCoordinator(
                recoveredStore,
                retryExecutor,
                retryStatus,
                retryObserver);

            await retryCoordinator.ProcessDueAsync(TestData.Now.AddMinutes(1).AddSeconds(1));

            Assert.Single(retryExecutor.Calls);
            Assert.Equal(2, retryExecutor.Calls[0].Printer.Id);
            Assert.Equal(1, retryStatus.Calls);
            Assert.Empty(recoveredStore.GetAll());
        }

        [Fact]
        public async Task AmbiguousPrint_ExplicitRetry_PrintsOnceAndClearsAmbiguity()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var job = store.Accept(
                213,
                new[] { TestData.CreateRecord(orderId: 213) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            store.MarkPrinting(job.JobId, job.Records[0].RecordId, TestData.Now);
            store.MarkPrintAmbiguous(
                job.JobId,
                job.Records[0].RecordId,
                "agent restart",
                TestData.Now);

            var retried = store.RetryFailedDocument(
                213,
                job.Records[0].DocumentKey,
                TestData.Now.AddMinutes(1));

            Assert.True(retried);
            Assert.Equal(PrintRecordState.Pending, job.Records[0].State);

            var executor = new FakePrintExecutor { Succeed = true };
            var statusClient = new FakeStatusClient { Succeed = true };
            var coordinator = CreateCoordinator(
                store,
                executor,
                statusClient,
                new FakeObserver());

            await coordinator.ProcessDueAsync(TestData.Now.AddMinutes(1).AddSeconds(1));

            Assert.Single(executor.Calls);
            Assert.Empty(store.GetAll());
        }

        [Fact]
        public async Task StatusSyncExhaustion_SurvivesRestart_AndRecoversWithoutReprinting()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(
                temp.Path,
                maxPrintAttempts: 5,
                maxSyncAttempts: 1);
            store.Accept(
                214,
                new[] { TestData.CreateRecord(orderId: 214) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var firstExecutor = new FakePrintExecutor { Succeed = true };
            var firstStatus = new FakeStatusClient { Succeed = false };
            var firstCoordinator = CreateCoordinator(
                store,
                firstExecutor,
                firstStatus,
                new FakeObserver());

            await firstCoordinator.ProcessDueAsync(TestData.Now);
            Assert.Single(firstExecutor.Calls);
            Assert.Single(store.GetAll());

            var recoveredStore = new PrintJobStore(
                temp.Path,
                maxPrintAttempts: 5,
                maxSyncAttempts: 1);
            var recoveredJob = Assert.Single(recoveredStore.GetAll());
            Assert.True(recoveredJob.Records[0].SyncAbandoned);

            var secondExecutor = new FakePrintExecutor { Succeed = true };
            var secondStatus = new FakeStatusClient { Succeed = true };
            var secondCoordinator = CreateCoordinator(
                recoveredStore,
                secondExecutor,
                secondStatus,
                new FakeObserver());

            await secondCoordinator.ProcessDueAsync(
                TestData.Now.Add(PrintRetryPolicy.GetDegradedSyncDelay()).AddSeconds(1));

            Assert.Empty(secondExecutor.Calls);
            Assert.Equal(1, secondStatus.Calls);
            Assert.Empty(recoveredStore.GetAll());
        }
    }
}
