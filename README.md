# RestoHub Printing Agent

Windows WinForms (.NET Framework 4.8) print agent. It prints RDLC
receipts/kitchen copies to network ESC/POS printers.

## Modes

- **Legacy (default):** `DurableJobsEnabled=false`. The agent listens for
  SignalR `Print(orderId, orderRDLC)` exactly as before.
- **Durable:** `DurableJobsEnabled=true` in `AppSettings.json`, matching the
  backend `Printing:DurableJobsEnabled=true`. Legacy `Print` is ignored;
  `PrintJobWakeup {jobId, orderId, version}` only triggers an HTTP claim.
  Startup, reconnect, and a bounded poll also reconcile, so a lost wake-up
  cannot lose a job.

Never enable durable mode on only one side for a branch: backend flag off +
agent durable means no jobs to claim; backend flag on + old agent means the
old agent will not print (by design, that is the cutover).

## Durable flow

1. Optional one-time device pairing code prompt. The returned device
   credential is stored only DPAPI-protected under
   `%AppData%\RestoHub\PrintingAgent\print-device.json`.
2. Claim jobs from `api/PrintJobs/claim` with staff JWT + agentCode and,
   when paired, deviceId/deviceCredential.
3. Persist claimed jobs in the local durable queue under AppData before
   printing. Lease tokens are DPAPI-protected at rest.
4. ACK `Received` → `Printing` → `Spooled` → `Printed`, or `Failed` for
   backend backoff/dead-letter. WhatsApp is sent only after `Printed` ACK.
5. If the Printed ACK fails after printing, the job stays
   `PrintedPendingAck` and only the ACK/WhatsApp is retried — never a
   reprint. A restart during `Printing`/`Spooled` becomes `Ambiguous` and
   needs manual reconciliation rather than an automatic duplicate.

`Printed` means the printer socket/spool accepted the job and the backend
ACK succeeded. Raw TCP cannot prove paper exited; paper/cover/jam sensing
depends on printer status support and Windows/Test verification.

## Operations

- Single-instance mutex prevents two agents on one PC.
- Structured JSON-lines logs under AppData `logs\`, with secret redaction.
- Tray icon with Show/Exit. `AutoStart=true` adds an HKCU Run entry;
  default is false.
- `ServerURL` must be HTTPS (HTTP only for loopback).

## Build / test (no CI/CD)

```powershell
dotnet build PrintingAgent.sln -c Release
dotnet run --project tests/PrintingAgent.Tests -c Release
```

Release output contains the exe, RDLC templates, and
`AppSettings.template.json`. Copy the template to `AppSettings.json` next
to the exe and configure it for Test first. Do not commit `AppSettings.json`,
`AppAuth.json`, `bin/`, or `obj/`.

## Rollback

Set backend `Printing:DurableJobsEnabled=false` and agent
`DurableJobsEnabled=false`, then restart the agent. Legacy printing resumes;
durable jobs remain visible in the backend for cancel/retry and local
`PrintedPendingAck`/`Ambiguous` jobs remain in the local queue for review.
