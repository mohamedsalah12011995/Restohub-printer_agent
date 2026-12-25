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

`RequirePaperStartedAck=true` is the default and requires the backend to
implement the `PaperStarted` ACK stage plus mandatory `printAttemptId`.
Setting it to `false` is a temporary compatibility mode for a backend that
has durable claim/ACK but not `PaperStarted` and possibly no
`printAttemptId` (`null` claims are accepted only in this mode): the local
marker still precedes bytes, but the server receives no mid-print fencing
signal and N1 attempt reset is unavailable, so the duplicate-print window
is wider. An Ambiguous null-attempt job is never auto-reprinted and cannot
use retry-no-paper; resolve it only by Return-to-server (then a fresh claim
may print) or Mark-printed. In this mode ACK/renew requests **omit**
`printAttemptId` entirely (never JSON null), so a backend DTO must treat it
as optional for compat claims. Rejected claims are logged with a reason and
counter and shown in status/tray, except the routine re-offer of an
Ambiguous same-attempt job, which is logged once per job without counter/
tray noise. The agent logs a warning at startup.

## Durable flow

1. Optional one-time device pairing code prompt. The returned device
   credential is stored only DPAPI-protected under
   `%AppData%\RestoHub\PrintingAgent\print-device.json`.
2. Claim jobs from `api/PrintJobs/claim` with staff JWT + agentCode and,
   when paired, deviceId/deviceCredential.
3. Persist claimed jobs in the local durable queue under AppData before
   printing. Lease tokens are DPAPI-protected at rest.
4. ACK `Received` → `Printing` → `Spooled` → `Printed`. `Failed` means
   **no byte was written** and is the only automatic-retry outcome.
   WhatsApp is sent only after `Printed` ACK, with a stable
   recipient-scoped `Idempotency-Key` header/form field (recipient hash, no
   phone plaintext) persisted before sending. The
   backend/WhatsApp endpoint must deduplicate that key; if it ignores it,
   a crash after provider acceptance but before local MarkSent can still
   duplicate the message.
5. Before the first socket byte, the agent persists a `paperStarted`
   marker. Partial-page/socket failure after that marker, or a restart
   during printing, becomes `Ambiguous`: no Failed ACK, no automatic
   retry/reprint. Use tray **Print queue** to mark it printed or return it
   to the server with the saved lease/attempt and an operator note.
   Returning a job with Paper bytes = YES requires a second explicit
   duplicate-risk confirmation and is audited as such.
6. If the Printed ACK fails after printing, the job stays
   `PrintedPendingAck` and only the ACK/WhatsApp is retried.
7. A corrupt local queue is quarantined and blocks claim/printing until an
   operator restores the backup or acknowledges it with an audit note.
8. Legacy workers and PrintTest are disabled in durable mode. Socket writes
   connect in `PrinterConnectTimeoutSeconds` (default 3) and writes are
   bounded by `PrinterWriteTimeoutSeconds`; lease renewal and heartbeat
   run independently of the print gate. 401 keeps loops alive with backoff
   and offers re-login/re-pair without clearing the queue.

Required backend behavior is specified in
`docs/durable-printing-server-contract.md` (stale-lease 409 at every stage,
idempotent Printed ACK, `printAttemptId`, paper-started fencing, Returned
reissue, lease renewal, replacement-device fencing). Do not cut over until
that contract is implemented and tested on Test.

`Printed` means the printer socket/spool accepted the job and the backend
ACK succeeded. Raw TCP cannot prove paper exited; paper/cover/jam sensing
depends on printer status support and Windows/Test verification.

## Operations

- Single-instance mutex prevents two agents on one PC.
- Structured JSON-lines logs under AppData `logs\`, with secret redaction.
- Tray icon with Show, Print queue, Re-login / re-pair, and Exit. `AutoStart=true` adds an HKCU Run entry;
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
