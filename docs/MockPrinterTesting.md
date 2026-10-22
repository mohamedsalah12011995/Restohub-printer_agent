# Local Print Agent: mock-printer integration testing

This document records the verified printing path, the safe local test setup, the
live/pilot checks that remain, and the exact evidence produced. It does not
change the backend or dashboard.

## 1. Scope and safety boundary

- The only new runtime test component is `PrintingAgent.MockPrinter`. It is a
  test-only console project and is not referenced by `PrintingAgent`.
- The mock listener binds to `127.0.0.1` only. It has no LAN/public bind option
  and needs no administrator privilege.
- Captured bytes prove TCP transport and ESC/POS generation only. They do **not**
  prove physical printing. Every capture metadata file records
  `PhysicalPrintConfirmed=false`.
- No production endpoint, printer setting, credential, queue, or business data
  was changed. No backend or dashboard file was modified.
- Do not point a production branch printer at the mock. Use a dedicated test
  branch/test printer mapping and one test order.
- Never commit `AppSettings.json`, `AppAuth.json`, queue documents, or capture
  files containing order/customer data.

## 2. Verified architecture and exact configuration

### 2.1 Agent configuration

`AppSettings.json` is read from `Environment.CurrentDirectory`. Its fields are:

| Key | Purpose |
|---|---|
| `ServerURL` | Backend base URL; must end in `/`. SignalR and API URLs are concatenated without adding a slash. |
| `SignalrURL` | Hub path, normally `PrintingHub`. |
| `AuthAPI` | Login path, normally `Auth/login/printingAgent`. |
| `GetOrderRecipeAPI` | Canonical payload path, normally `Order/GetOrderRDLC`; the agent appends `/{orderId}`. |
| `UpdateOrderPrintingStatusAPI` | Status path, normally `Order/SetPrintedOrderItems`. |
| `WhatsAppSendMessageAPI` | Existing WhatsApp path; best effort. |
| `WhatsAppSendDocumentAPI` | Existing WhatsApp document path; best effort. |
| `QueueDirectory` | Optional durable queue path. Relative paths resolve from the working directory; default `PrintQueue`. |
| `MaxPrintAttempts` | Optional per-document print attempt limit; default `5`. |

`AppAuth.json` is also read from the current directory. It is plaintext and is
written by the existing login dialog. It must be treated as a secret and must
not be copied into logs, test output, or source control.

### 2.2 Exact print-event and API flow

1. `Main.InitSignalR` builds a `HubConnection` with
   `Setting.ServerURL + Setting.SignalrURL`, automatic reconnect, and the JSON
   protocol.
2. `PrintEventContract` registers `Connection.On<int, object>("Print", ...)`.
   The backend supplies the order ID and an optional inline payload. The inline
   payload is ignored.
3. The handler enqueues the order ID in a channel. Invalid order IDs
   (`orderId <= 0`) are rejected before intake.
4. `PrintOrderAsync` calls
   `GET {ServerURL}{GetOrderRecipeAPI}/{orderId}` with the Bearer token and
   deserializes `PrintResult { header, data: List<PrintRecord> }`.
5. Each `PrintRecord` contains `PrintData` (`OrderRDLC`) and `Printer`
   (`PrinterDto`). A self-order (`PrintData.IsSelfOrder == true`) is skipped. A
   non-default printer keeps only order items whose `IsPrinted` is false.
6. The first non-empty logo URL is fetched independently with
   `Accept: */*`. A failed/empty/invalid logo is replaced by a 1x1 transparent
   PNG placeholder; the order is still accepted and the failure is logged.
7. `PrintJobStore.Accept` atomically persists the complete payload and logo
   bytes. An existing queue document for the same order causes the duplicate
   notification to be ignored.
8. `PrintJobCoordinator` claims a due record as `Printing`, calls
   `Main.SendToPrinter`, then marks it `Printed`; status synchronization is a
   separate step. A status failure never causes a reprint.

### 2.3 Printer selection and transport

Printer selection is **backend-driven**, not configured in `AppSettings.json`.
The relevant payload fields are:

```json
{
  "Id": 999,
  "Name": "Test printer",
  "IPAddress": "127.0.0.1",
  "Port": "19100",
  "IsDefault": true,
  "BranchId": 999
}
```

- `IsDefault=true` selects `DineInReceipt.rdlc`, `DriveThruReceipt.rdlc`, or
  `OrderReceipt.rdlc` according to `OrderType`; a non-default printer selects
  `SubOrderReceipt.rdlc`.
- `Port` is a string. A missing, invalid, or out-of-range value falls back to
  `9100`.
- The agent uses no Windows printer driver. `NetworkRDLCPrinter` renders the
  RDLC to EMF, converts each page to an ESC/POS monochrome raster image, and
  writes it over raw TCP to `IPAddress:Port`.
- The generated page bytes start with `GS v 0` (`1D 76 30 00`), contain raster
  data, have line feeds between pages, and end with a full cut command
  `GS V 0` (`1D 56 00`).
- The transport first opens a 2-second TCP reachability probe and then opens a
  second connection for the document. There is no printer acknowledgement.
  Successful return means the bytes were written and flushed, not that paper
  was produced.
- A transport exception after writing started becomes
  `PrintOutcomeUnknownException`; the record becomes `Ambiguous` and is never
  retried automatically. Exceptions before writing are retryable.

### 2.4 Status synchronization and queue completion

After printing, the agent calls
`POST {ServerURL}{UpdateOrderPrintingStatusAPI}` with the persisted `OrderRDLC`
and Bearer token. The current contract is order-wide, not per document. A
successful status call marks that record status-synced. A queue document is
deleted only when every record is `Printed`, status-synced, and notification
handling has been attempted. Failed/ambiguous records are retained for an
explicit operator decision.

## 3. Test environment and procedure

See `TestEnvironment/README.md` for the templates and isolation steps. The
essential configuration is also shown in
`TestEnvironment/AppSettings.mock.example.json`.

### 3.1 Without live credentials or a physical printer

These tests are fully local and were executed:

```powershell
dotnet test PrintingAgent.Tests\PrintingAgent.Tests.csproj -c Debug `
    --filter "FullyQualifiedName~MockPrinterServerTests|FullyQualifiedName~NetworkRDLCPrinterTests|FullyQualifiedName~LocalPrintPipelineTests"
```

The new tests cover:

| Test area | Evidence |
|---|---|
| Mock listener is loopback-only | `LocalEndPoint.Address == 127.0.0.1`; no non-loopback bind is possible. |
| Raw capture | Known bytes are received and written unchanged to a unique `.bin` file. |
| Metadata | Connection time, correlation ID, byte count, remote endpoint, outcome, and `PhysicalPrintConfirmed=false` are written. |
| Multiple connections | Two connections produce two distinct capture/metadata pairs. |
| Clean shutdown | Listener is closed, shutdown is idempotent, no admin required. |
| Connection drop | `DropAfterBytes` records `connection-dropped-by-mock`; client may observe a reset. |
| Immediate close | `CloseImmediately` records `closed-immediately` and zero bytes. |
| Slow accept | `AcceptDelay` is recorded; it is an application delay, not guaranteed network delay. |
| Real renderer/transport | The actual `NetworkRDLCPrinter` renders `OrderReceipt.rdlc`, produces ESC/POS bytes, uses the probe plus document connection, and ends with the cut command. |
| Unreachable port | The real probe returns false before a document write. |
| Queue pipeline | A real `PrintJobStore` -> coordinator -> actual RDLC renderer/ESC/POS -> mock TCP -> fake status callback completes and deletes the queue document only after synchronization. |

The actual capture output is written under the test's temporary directory
(`%TEMP%\PrintingAgentTests\<guid>\`); the automated test removes it after the
assertions. The test asserts a non-empty document capture, the
`1D 76 30 00` raster header, the `1D 56 00` cut trailer, and
`PhysicalPrintConfirmed=false`. For manual runs, use the mock's `--output`
directory and retain the `.bin`/`.metadata.json` files as evidence until the
result is recorded.

### 3.2 Manual mock run (no physical printer)

1. Build the mock (`PrintingAgent.MockPrinter/README.md`).
2. Start it on `127.0.0.1:19100` with a test capture directory.
3. In an isolated test agent directory, use the test `AppSettings.json` and
   start `PrintingAgent.exe`.
4. Log in with the dedicated test branch/account.
5. Configure only the **test branch** printer to `127.0.0.1:19100`.
6. Deliver one test order, then observe:
   - the agent Log window markers in section 4;
   - one empty probe capture and one non-empty document capture;
   - the queue document appearing and then being removed after status sync.
7. Do not claim physical printing; inspect the bytes and metadata only.

### 3.3 Live backend test (blocked)

A live run requires all of the following, none of which were provided:

- a dedicated test backend/branch and its URL;
- a dedicated test agent account and branch printing code;
- a test-branch printer mapping to the mock (or a test printer);
- a test order that is not real customer data;
- a read-only way to verify `SetPrintedOrderItems`/`IsPrinted`;
- an approved window for reconnect/restart testing.

Because these were unavailable, **no authenticated live backend test, SignalR
registration test, live payload test, or live status-sync test was executed.**
The deployed URL must not be used with production credentials or a production
branch for this test. The existing hub registration is not strongly
authenticated, so the test branch must be isolated.

The exact Phase 2 sequence, prerequisite gate, fault matrix, and evidence
template are in `docs/LiveBackendIntegrationTest.md`. Complete
`TestEnvironment/PrerequisiteChecklist.md` before using any live environment.

If the inputs become available, execute the matrix below in this order: login,
registration, one Print event, canonical payload/logo, durable acceptance,
mock capture, status sync, duplicate event, reconnect, restart, then failure
cases. Record the agent log and capture filenames for every step.

The test branch's exact `PrintingAgentCode` is required. Login does not enforce
branch membership, so a wrong code can authenticate but receive no `Print`
events. Verify a real event, not just login or registration. The backend's
`onlineAgents` routing table is in-process; use a single test backend instance
or confirm routing affinity.

### 3.4 Physical-printer test (not executed)

A physical test requires an isolated test printer and test paper. Configure the
test branch to the test printer's real IP/port and repeat the live procedure.
The only proof of physical success is observation at the printer; the current
TCP protocol has no printer acknowledgement. Never redirect real orders to a
test printer and never describe the mock capture as physical success.

## 4. Expected log markers and pass/fail criteria

The Log window is in-memory; capture evidence should be recorded before closing
the agent. Typical successful markers are:

```text
SignalR  Print event received for order #<id>; queued for canonical payload retrieval. Inline payload was ignored.
Intake   Order #<id>: fetching the canonical payload (attempt 1 of 6).
Intake   Order #<id>: canonical payload retrieved.
Intake   Order #<id>: payload contains <n> printable document(s).
PrintOrderAsync  Order #<id> accepted and persisted for <n> printer job(s).
PrintQueue  Printing order #<id> on <printer> (attempt 1).
PrintQueue  Order #<id> printed on <printer>.
PrintQueue  Order #<id> printed items synced with the backend.
```

Failure/ambiguity markers include:

```text
PrintQueue  Order #<id> on <printer> failed: <error>
PrintQueue  Order #<id> printed, but status sync failed: <error>
PrintQueue  Order #<id> on <printer> has an unknown physical outcome; automatic retry is disabled.
PrintQueue  Order #<id> ... resolved manually; no reprint was performed.
```

Pass criteria:

- The test order reaches the right test branch and printer.
- Queue acceptance occurs only after payload and logo persistence.
- The mock receives one empty probe and one non-empty document capture.
- The document capture contains `1D 76 30 00` at the start and `1D 56 00` at
  the end, and its metadata says `PhysicalPrintConfirmed=false`.
- The agent reports `printed on ...` and then `printed items synced ...`.
- A duplicate delivered while the same order's queue document still exists
  produces only an ignored-duplicate log, not a second document capture.
  Suppression is queue-based; a duplicate after queue completion can reprint,
  because there is no stable event ID or exactly-once guarantee.
- Reconnect/restart does not automatically reprint a completed or ambiguous
  document.

A test is a failure, not a pass, if any required step is skipped, the backend
was not actually contacted, the status was not observed, or the only evidence
is a mock capture for a claim about physical printing.

## 5. Test matrix

| Scenario | Automated/local evidence | Live backend | Physical printer |
|---|---|---|---|
| Config loads and queue initializes | Existing `SettingTests`, queue tests | Test manually | N/A |
| Login with test agent | `HttpHelper` transport only | Required | N/A |
| SignalR connect/register | In-process SignalR tests | Required | N/A |
| Two-argument `Print` binding | SignalR contract tests | Required | N/A |
| Canonical payload fetch | Intake/HTTP tests | Required | N/A |
| Logo download/placeholder | `HttpHelperTests`, intake tests | Required | N/A |
| Durable acceptance/restart | Queue/coordinator tests; new local pipeline | Required for full path | N/A |
| RDLC/EMF/ESC-POS generation | New real renderer test | Required in path | Output at printer |
| Raw TCP bytes/probe | New mock transport tests | Required | Required |
| Status synchronization | Coordinator fake tests; local fake status | Required and verify read-only | N/A |
| Duplicate notification | Existing store/coordinator tests (active-queue suppression only) | Required; test both while queued and after completion | N/A |
| Hub disconnect/reconnect | Existing SignalR tests | Required with approved window | N/A |
| Agent restart recovery | Existing queue/coordinator tests | Required | N/A |
| HTTP timeout/non-success | `HttpHelper`/test fixtures only | Not run; needs test harness or test endpoint | N/A |
| Empty payload/invalid order ID | Intake/contract tests | Not run | N/A |
| Printer connection refused | New mock/local probe test | Required if test branch allowed | N/A |
| Connection drop after bytes | New mock drop test; existing ambiguity tests | Not run | Ambiguity check only |
| Delayed accept | New mock delay test | Not run; TCP handshake may still complete | N/A |
| Paper out/cover open/cutter failure | Not simulated | Not run | Required |

## 6. Results recorded

### Automated

- Full suite: `61` passed, `0` failed, `0` skipped
  (`dotnet test PrintingAgent.sln -c Debug --no-restore`).
- New mock/transport/pipeline subset: `9` passed (see section 3.1).
- Standalone mock executable smoke check: passed on an ephemeral loopback port;
  a sent 7-byte ESC/POS prefix was captured byte-for-byte and its metadata
  reported `PhysicalPrintConfirmed=false`.
- Build: `dotnet build PrintingAgent.sln -c Debug --no-restore` succeeded with
  `0` errors and `2` NuGet warnings (`NU1603`, `Microsoft.SqlServer.Types`
  resolution). An earlier in-place build was transiently blocked by an open
  `PrintingAgent.exe`/Visual Studio file handle; no process was terminated, and
  the exact build succeeded after the handle was released.

### Live and physical

- Live backend: **not executed**; blockers are listed in section 3.3 and the
  prerequisite gate is in `docs/LiveBackendIntegrationTest.md`.
- Physical printer: **not executed**; no physical printer was available.
- Mock transport: **executed and passed**; it is not evidence of physical
  printing.

## 7. Rollback and cleanup

1. Stop the mock and the test agent normally.
2. Delete only the isolated test queue and capture directory.
3. Remove the test agent working directory and test branch printer mapping
   using the test environment's normal procedure.
4. Do not delete or reset tracked `PrintingAgent/bin`, `PrintingAgent/obj`, or
   other repository artifacts. Do not use `git reset`, `git clean`, or
   destructive checkout operations.
5. Do not leave a production branch pointing at `127.0.0.1`.
6. If a live test created a test order, remove it only through the approved
   test-data cleanup path. Do not alter production orders.

## 8. Remaining risks and limitations

- The mock cannot validate printer firmware, paper, cutter, or physical output.
- The current transport has no printer acknowledgement; a flushed TCP write is
  not proof of printing.
- Raw TCP connection drops after bytes may produce an ambiguous outcome. The
  mock records the drop, but the agent's exact client-side observation depends
  on OS buffering; it must remain an operator-resolved ambiguity.
- The agent has no automatic replay for orders created while it was offline; the
  backend has no outbox or stable print-event IDs.
- Status synchronization is order-wide, not per printer/document. It cannot
  prove multi-printer item status correctness.
- The hub registration is not strongly authenticated; isolate test credentials
  and the test branch.
- Logs are in-memory; capture files and queue observations are required for
  durable evidence.
- Live backend and physical-printer validation remain pending and must not be
  reported as passed until actually executed.
