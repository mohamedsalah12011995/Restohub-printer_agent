using System;
using System.Collections.Generic;
using PrintingAgent.Models;

namespace PrintingAgent.Printing
{
    /// <summary>
    /// Lifecycle of one persisted print record (one printer for one order).
    /// </summary>
    public enum PrintRecordState
    {
        Pending = 0,
        Printing = 1,
        Printed = 2,
        Failed = 3,

        /// <summary>
        /// The agent started the ESC/POS operation but cannot prove whether the
        /// printer received the complete document. This state is never retried
        /// automatically; an operator must resolve it from the local Log window.
        /// </summary>
        Ambiguous = 4
    }

    /// <summary>
    /// Durable representation of an accepted order. The complete backend payload and
    /// the logo bytes are stored so the order can still be rendered after the agent
    /// loses connectivity to the backend.
    /// </summary>
    public sealed class PersistedPrintJob
    {
        public string JobId { get; set; }
        public int OrderId { get; set; }
        public string AgentCode { get; set; }
        public DateTime AcceptedAtUtc { get; set; }
        public string LogoBase64 { get; set; }
        public List<PersistedPrintRecord> Records { get; set; } = new List<PersistedPrintRecord>();

        public bool IsComplete()
        {
            if (Records == null || Records.Count == 0)
                return false;

            foreach (var record in Records)
            {
                if (record == null ||
                    record.State != PrintRecordState.Printed ||
                    !record.StatusSynced ||
                    !record.NotificationAttempted)
                    return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Durable state for a single printer output of an order.
    /// </summary>
    public sealed class PersistedPrintRecord
    {
        public string RecordId { get; set; }

        /// <summary>
        /// Stable identity of one physical document (printer + default/sub receipt),
        /// independent of the record's position in the payload.
        /// </summary>
        public string DocumentKey { get; set; }

        public PrintRecord Job { get; set; }
        public PrintRecordState State { get; set; }
        public int PrintAttempts { get; set; }
        public DateTime? NextPrintAttemptAtUtc { get; set; }
        public DateTime? PrintedAtUtc { get; set; }
        public string LastPrintError { get; set; }

        /// <summary>Set once an ambiguous outcome has been surfaced in this process.</summary>
        public bool AmbiguityReported { get; set; }

        /// <summary>Set once a final print failure has been surfaced in this process.</summary>
        public bool FailureReported { get; set; }

        /// <summary>Audit flag for an operator resolving an ambiguous job as printed.</summary>
        public bool ManuallyResolvedAsPrinted { get; set; }

        public bool StatusSynced { get; set; }
        public int SyncAttempts { get; set; }
        public bool SyncAbandoned { get; set; }
        public DateTime? NextSyncAttemptAtUtc { get; set; }
        public string LastSyncError { get; set; }
        public bool NotificationAttempted { get; set; }
    }

    public sealed class DuePrintRecord
    {
        public DuePrintRecord(PersistedPrintJob job, PersistedPrintRecord record)
        {
            Job = job;
            Record = record;
        }

        public PersistedPrintJob Job { get; }
        public PersistedPrintRecord Record { get; }

        public byte[] LogoBytes =>
            string.IsNullOrEmpty(Job?.LogoBase64)
                ? Array.Empty<byte>()
                : Convert.FromBase64String(Job.LogoBase64);
    }
}
