using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace PrintingAgent
{
    public class PrintJobWakeup
    {
        public Guid JobId { get; set; }
        public int OrderId { get; set; }
        public int Version { get; set; }
    }

    public class DurablePrintJob
    {
        public Guid Id { get; set; }
        public int OrderId { get; set; }
        public int CompanyId { get; set; }
        public int BranchId { get; set; }
        public int? DepartmentId { get; set; }
        public int? PrinterId { get; set; }
        public int CopyNumber { get; set; }
        public string Reason { get; set; }
        public int Priority { get; set; }
        public string Status { get; set; }
        public int AttemptCount { get; set; }
        public Guid? PrintAttemptId { get; set; }
        [JsonProperty("leaseToken")]
        public string LeaseToken { get; set; }
        // Claim responses deserialize the lease; local queue serialization
        // must never persist it in plaintext (ProtectedLeaseToken is used).
        public bool ShouldSerializeLeaseToken() => false;
        public DateTime? LeaseExpiresAtUtc { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public string IdempotencyKey { get; set; }
        public DateTime? ServerTimeUtc { get; set; }
    }

    public class ClaimPrintJobsResponse
    {
        public List<DurablePrintJob> Jobs { get; set; } = new List<DurablePrintJob>();
        public DateTime? ServerTimeUtc { get; set; }
    }

    public class PrintHeartbeatResponse
    {
        public DateTime ServerTimeUtc { get; set; }
        public int PendingCount { get; set; }
        public int BranchId { get; set; }
    }

    public class PairPrintDeviceResponse
    {
        public Guid DeviceId { get; set; }
        public string DeviceCredential { get; set; }
        public int CompanyId { get; set; }
        public int BranchId { get; set; }
        public List<int> AllowedPrinterIds { get; set; } = new List<int>();
        public List<int> AllowedDepartmentIds { get; set; } = new List<int>();
        public DateTime? ServerTimeUtc { get; set; }
    }

    public static class LocalPrintStates
    {
        public const string Claimed = "Claimed";
        public const string Received = "Received";
        public const string Printing = "Printing";
        public const string Spooled = "Spooled";
        public const string PrintedPendingAck = "PrintedPendingAck";
        public const string PrintedAcked = "PrintedAcked";
        public const string Failed = "Failed";
        public const string DeadLetter = "DeadLetter";
        public const string Ambiguous = "Ambiguous";
        public const string Superseded = "Superseded";
    }

    public class LocalPrintJob
    {
        public DurablePrintJob Job { get; set; }
        public string State { get; set; }
        public string ProtectedLeaseToken { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
        public DateTime? NextAttemptAtUtc { get; set; }
        public string LastError { get; set; }
        public bool WhatsAppPending { get; set; }
        public bool WhatsAppSent { get; set; }
        public string WhatsAppIdempotencyKey { get; set; }
        // PaperStarted is the legacy crash marker. It is written before the
        // PaperStarted ACK, so by itself it does NOT prove a byte was sent.
        public bool PaperStarted { get; set; }
        public bool PaperMarkerWritten { get; set; }
        public bool PaperStartedAckAccepted { get; set; }
        public bool PaperBytesWritten { get; set; }
        public DateTime? PaperStartedAtUtc { get; set; }
        public string OperatorResolution { get; set; }
        public string OperatorNote { get; set; }
        public DateTime? OperatorResolvedAtUtc { get; set; }
        public List<string> CompletedRecordKeys { get; set; } = new List<string>();
    }
}
