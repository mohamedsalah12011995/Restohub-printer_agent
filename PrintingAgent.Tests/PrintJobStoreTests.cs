using System;
using System.Collections.Generic;
using System.IO;
using PrintingAgent.Models;
using PrintingAgent.Printing;
using Xunit;

namespace PrintingAgent.Tests
{
    public sealed class PrintJobStoreTests
    {
        [Fact]
        public void Accept_PersistsCompleteJob_AndReloadsIt()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var record = TestData.CreateRecord();
            var logo = new byte[] { 1, 2, 3 };

            var accepted = store.Accept(
                100,
                new[] { record },
                logo,
                "agent-1",
                TestData.Now);

            Assert.NotNull(accepted);
            Assert.Single(Directory.GetFiles(temp.Path, "job-*.json"));

            var reloadedStore = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var jobs = reloadedStore.GetAll();

            var job = Assert.Single(jobs);
            Assert.Equal(100, job.OrderId);
            Assert.Equal("agent-1", job.AgentCode);
            Assert.Equal(Convert.ToBase64String(logo), job.LogoBase64);

            var persistedRecord = Assert.Single(job.Records);
            Assert.Equal(PrintRecordState.Pending, persistedRecord.State);
            Assert.False(string.IsNullOrWhiteSpace(persistedRecord.DocumentKey));
            Assert.Equal("Main printer", persistedRecord.Job.Printer.Name);
            Assert.Equal(2, persistedRecord.Job.PrintData.OrderItems.Count);
            Assert.Empty(Directory.GetFiles(temp.Path, "job-*.tmp"));
        }

        [Fact]
        public void Recovery_ConvertsInterruptedPrintToAmbiguous_AndKeepsAttemptCount()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path);
            var job = store.Accept(
                101,
                new[] { TestData.CreateRecord(orderId: 101) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            store.MarkPrinting(
                job.JobId,
                job.Records[0].RecordId,
                TestData.Now);

            var recoveredStore = new PrintJobStore(temp.Path);
            var recovered = Assert.Single(recoveredStore.GetAll());
            var record = Assert.Single(recovered.Records);

            Assert.Equal(PrintRecordState.Ambiguous, record.State);
            Assert.Equal(1, record.PrintAttempts);
            Assert.Null(record.NextPrintAttemptAtUtc);
            Assert.False(record.AmbiguityReported);
            Assert.Contains("may have received", record.LastPrintError);
        }

        [Fact]
        public void PrintedNotificationAndSyncedJob_IsDeleted()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path);
            var job = store.Accept(
                102,
                new[] { TestData.CreateRecord(orderId: 102) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var recordId = job.Records[0].RecordId;

            store.MarkPrinting(job.JobId, recordId, TestData.Now);
            store.MarkPrinted(job.JobId, recordId, TestData.Now);
            store.MarkNotificationAttempted(job.JobId, recordId);

            Assert.Single(store.GetAll());

            store.MarkStatusSynced(job.JobId, recordId);

            Assert.Empty(store.GetAll());
            Assert.Empty(Directory.GetFiles(temp.Path, "job-*.json"));
        }

        [Fact]
        public void CorruptDocument_IsQuarantined_WithoutBlockingValidJobs()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path);
            store.Accept(
                103,
                new[] { TestData.CreateRecord(orderId: 103) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            File.WriteAllText(
                Path.Combine(temp.Path, "job-999-broken.json"),
                "{ this is not valid json");

            var reloadedStore = new PrintJobStore(temp.Path);

            Assert.Single(reloadedStore.GetAll());
            Assert.Single(Directory.GetFiles(
                Path.Combine(temp.Path, "corrupt"),
                "*.json"));
        }

        [Fact]
        public void LockedDocument_FailsStartup_InsteadOfBeingQuarantined()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path);
            store.Accept(
                109,
                new[] { TestData.CreateRecord(orderId: 109) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var document = Assert.Single(Directory.GetFiles(temp.Path, "job-*.json"));

            using (new FileStream(document, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<IOException>(() => new PrintJobStore(temp.Path));
            }

            Assert.True(File.Exists(document));
            Assert.False(Directory.Exists(Path.Combine(temp.Path, "corrupt")));
        }

        [Fact]
        public void DuplicateActiveOrder_IsRejected()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path);

            var first = store.Accept(
                104,
                new[] { TestData.CreateRecord(orderId: 104) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var duplicate = store.Accept(
                104,
                new[] { TestData.CreateRecord(orderId: 104) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            Assert.NotNull(first);
            Assert.Null(duplicate);
            Assert.Single(store.GetAll());
        }

        [Fact]
        public void OrderWithOnlyFailedRecords_RequiresExplicitRetry()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 1);
            var job = store.Accept(
                105,
                new[] { TestData.CreateRecord(orderId: 105) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var recordId = job.Records[0].RecordId;
            store.MarkPrinting(job.JobId, recordId, TestData.Now);
            store.MarkPrintFailed(job.JobId, recordId, "offline", TestData.Now);

            Assert.Equal(PrintRecordState.Failed, job.Records[0].State);

            var duplicate = store.Accept(
                105,
                new[] { TestData.CreateRecord(orderId: 105) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            Assert.Null(duplicate);
            Assert.Single(store.GetAll());

            var retried = store.RetryFailedDocument(
                105,
                job.Records[0].DocumentKey,
                TestData.Now);

            Assert.True(retried);
            Assert.Single(store.GetAll());
            Assert.Equal(PrintRecordState.Pending, job.Records[0].State);
            Assert.Equal(0, job.Records[0].PrintAttempts);
        }

        [Fact]
        public void PartialSuccess_ExplicitRetryReprintsOnlyFailedDocument_AfterRestart()
        {
            using var temp = new TempDirectory();
            var now = DateTime.UtcNow;
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 1);
            var firstRecord = TestData.CreateRecord(orderId: 106, printerId: 1, isDefault: true);
            var secondRecord = TestData.CreateRecord(orderId: 106, printerId: 2, isDefault: false);

            var job = store.Accept(
                106,
                new[] { firstRecord, secondRecord },
                new byte[] { 1, 2, 3 },
                "agent-1",
                now);

            store.MarkPrinting(job.JobId, job.Records[0].RecordId, now);
            store.MarkPrinted(job.JobId, job.Records[0].RecordId, now);
            store.MarkNotificationAttempted(job.JobId, job.Records[0].RecordId);
            store.MarkStatusSynced(job.JobId, job.Records[0].RecordId);

            store.MarkPrinting(job.JobId, job.Records[1].RecordId, now);
            store.MarkPrintFailed(job.JobId, job.Records[1].RecordId, "sub printer offline", now);

            Assert.Equal(PrintRecordState.Printed, job.Records[0].State);
            Assert.True(job.Records[0].StatusSynced);
            Assert.Equal(PrintRecordState.Failed, job.Records[1].State);

            var duplicate = store.Accept(
                106,
                new[] { firstRecord, secondRecord },
                Array.Empty<byte>(),
                "agent-1",
                now);

            Assert.Null(duplicate);
            Assert.Single(store.GetAll());

            var recoveredStore = new PrintJobStore(temp.Path, maxPrintAttempts: 1);
            var recovered = Assert.Single(recoveredStore.GetAll());
            var printedKey = recovered.Records[0].DocumentKey;
            var failedKey = recovered.Records[1].DocumentKey;
            var printedPayloadItemCount = recovered.Records[0].Job.PrintData.OrderItems.Count;
            var unreportedFailure = Assert.Single(recoveredStore.GetUnreportedFailures());
            Assert.Equal(failedKey, unreportedFailure.Record.DocumentKey);

            Assert.False(recoveredStore.RetryFailedDocument(106, printedKey, now.AddMinutes(1)));
            Assert.Equal(PrintRecordState.Printed, recovered.Records[0].State);

            Assert.True(recoveredStore.RetryFailedDocument(106, failedKey, now.AddMinutes(1)));
            Assert.Equal(2, printedPayloadItemCount);
            Assert.Equal(PrintRecordState.Printed, recovered.Records[0].State);
            Assert.True(recovered.Records[0].StatusSynced);
            Assert.True(recovered.Records[0].NotificationAttempted);
            Assert.Equal(PrintRecordState.Pending, recovered.Records[1].State);
            Assert.Equal(0, recovered.Records[1].PrintAttempts);
            Assert.Equal(Convert.ToBase64String(new byte[] { 1, 2, 3 }), recovered.LogoBase64);
        }

        [Fact]
        public void OrphanTemporaryWrite_IsRemoved_WithoutBlockingValidJobs()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path);
            store.Accept(
                108,
                new[] { TestData.CreateRecord(orderId: 108) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var orphan = Path.Combine(temp.Path, "job-108-interrupted.json.deadbeef.tmp");
            File.WriteAllText(orphan, "{ partial");

            var reloadedStore = new PrintJobStore(temp.Path);

            Assert.Single(reloadedStore.GetAll());
            Assert.False(File.Exists(orphan));
        }

        [Fact]
        public void MarkPrinting_CannotClaimTheSameRecordTwice()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path);
            var job = store.Accept(
                109,
                new[] { TestData.CreateRecord(orderId: 109) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var recordId = job.Records[0].RecordId;
            store.MarkPrinting(job.JobId, recordId, TestData.Now);

            Assert.Throws<InvalidOperationException>(() =>
                store.MarkPrinting(job.JobId, recordId, TestData.Now));
        }

        [Fact]
        public async System.Threading.Tasks.Task ConcurrentAccepts_AreSerializedAndPersisted()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path);

            await System.Threading.Tasks.Task.WhenAll(
                System.Threading.Tasks.Task.Run(() => store.Accept(
                    110,
                    new[] { TestData.CreateRecord(orderId: 110) },
                    Array.Empty<byte>(),
                    "agent-1",
                    TestData.Now)),
                System.Threading.Tasks.Task.Run(() => store.Accept(
                    111,
                    new[] { TestData.CreateRecord(orderId: 111) },
                    Array.Empty<byte>(),
                    "agent-1",
                    TestData.Now)));

            var reloadedStore = new PrintJobStore(temp.Path);

            Assert.Equal(2, reloadedStore.GetAll().Count);
            Assert.Equal(2, Directory.GetFiles(temp.Path, "job-*.json").Length);
        }

        [Fact]
        public void Accept_RejectsEmptyRecordList()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path);

            Assert.Throws<ArgumentException>(() => store.Accept(
                106,
                new List<PrintRecord>(),
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now));
        }

        [Fact]
        public void DuePrintRecords_RespectRetryTime()
        {
            using var temp = new TempDirectory();
            var store = new PrintJobStore(temp.Path, maxPrintAttempts: 5);
            var job = store.Accept(
                107,
                new[] { TestData.CreateRecord(orderId: 107) },
                Array.Empty<byte>(),
                "agent-1",
                TestData.Now);

            var recordId = job.Records[0].RecordId;

            Assert.Single(store.GetDuePrintRecords(TestData.Now));

            store.MarkPrinting(job.JobId, recordId, TestData.Now);
            Assert.Empty(store.GetDuePrintRecords(TestData.Now));

            store.MarkPrintFailed(
                job.JobId,
                recordId,
                "printer unreachable",
                TestData.Now);

            Assert.Empty(store.GetDuePrintRecords(TestData.Now));
            Assert.Single(store.GetDuePrintRecords(
                TestData.Now.Add(PrintRetryPolicy.GetPrintDelay(1)).AddSeconds(1)));
        }
    }
}
