# Phase 2 — Controlled live backend integration test

## Current status

**Live execution is blocked.** The local preflight and automated suite pass, but
no authorized test backend, test branch, test agent account, branch printing
code, test printer mapping, test-order path, or read-only status verifier has
been provided. No production endpoint, credential, branch, printer, order, or
queue was used.

| Evidence class | Status |
|---|---|
| Automated tests | **PASS** — `61` passed, `0` failed, `0` skipped |
| Build | **PASS** — `0` errors, `2` `NU1603` warnings |
| Standalone mock transport | **PASS** — bytes captured on a loopback port |
| Live authentication / SignalR / payload / status | **BLOCKED** — prerequisites absent |
| Physical printing | **NOT EXECUTED** — no physical printer or paper |

A mock capture proves TCP delivery and ESC/POS generation only. It never proves
paper output, cutter operation, alignment, or printer interpretation. Every
capture metadata file must retain `PhysicalPrintConfirmed=false`.

## 1. Safety boundary

1. Use a dedicated test backend and a dedicated test branch/tenant. Never use
   production credentials, a production branch, or a real customer order.
2. Use one test order with no real customer name, phone, address, or payment
   data.
3. Change only the **test branch** printer mapping. Do not change production
   printer mappings or production agent configuration.
4. Run the mock and the agent on the same Windows host. The mock binds only to
   `127.0.0.1`; a remote backend still routes the agent to its own loopback.
5. Use an isolated agent directory and a new test queue. Preserve existing
   uncommitted work, tracked `PrintingAgent/bin`/`PrintingAgent/obj` artifacts,
   and any existing queue data.
6. Do not edit backend or dashboard source code. Do not add backend endpoints or
   weaken authentication to make a test pass.
7. Do not retry an ambiguous print automatically. Resolve it only through the
   agent's operator-facing controls after deciding whether a duplicate is
   acceptable.
8. Report blocked steps as blocked. Do not convert a mock capture into a claim
   of physical success.

## 2. Verified agent behavior relevant to the live test

This section records what the current source actually does. Do not assume that
setting a printer IP in `AppSettings.json` redirects printing; it does not.

### 2.1 Configuration and startup

- `AppSettings.json` is loaded from `Environment.CurrentDirectory`, not from the
  executable's directory. Start the agent with the isolated test directory as
  its working directory.
- `ServerURL` must include the trailing `/`. `SignalrURL` is `PrintingHub`.
- The current API paths are:
  - `Auth/login/printingAgent`
  - `Order/GetOrderRDLC/{orderId}`
  - `Order/SetPrintedOrderItems`
- `QueueDirectory` is optional and should be an absolute test-only path.
  `MaxPrintAttempts` defaults to `5`.
- The durable queue and its worker start **before** the login dialog. A non-empty
  test queue could therefore print before authentication. Use a new, empty
  queue for the baseline test. This behavior is needed for the restart/recovery
  fault test.
- `AppAuth.json` stores authentication fields in plaintext. Do not copy a
  production file or commit a test one.
- The agent log is in-memory. Record the visible log before closing the agent;
  there is no durable log file.

### 2.2 Login and SignalR registration

The login form sends:

```json
{
  "printingCode": "<test branch printing code>",
  "email": "<test agent email>",
  "password": "<test agent password>"
}
```

The backend login flow checks the email/password and creates a token. It does
**not** use `printingCode` to authorize the user (the branch/role check is
commented out). The agent then connects to `PrintingHub` and invokes:

```text
Register(<BranchPrintingCode entered at login>)
```

The backend's `SendToPrinter` looks up agents with
`Accessor.Get(branchId)`. The branch's `PrintingAgentCode` is the encrypted
branch identifier. Therefore the code entered in the agent must be the test
branch's exact `PrintingAgentCode`, not an arbitrary label or a printing code
from another branch.

Consequences to verify during the live test:

- Login success alone does **not** prove routing. A wrong code can authenticate
  but register under a key the backend never uses.
- The required routing proof is both the agent's
  `Agent registered: Agent Registered, AgentCode = ...` log and a real `Print`
  event being received for the test order.
- The hub's `Register` method is not strongly authenticated; isolation of the
  test branch is mandatory.
- `onlineAgents` is an in-process dictionary. Use a single backend instance (or
  confirm the test environment's routing affinity); otherwise a Print event may
  reach a different instance that does not hold the agent's connection.

### 2.3 Printer selection and payload

The agent does not read a printer IP or port from `AppSettings.json`. It uses the
backend-supplied `PrintRecord.Printer`:

```text
Printer.IPAddress
Printer.Port
Printer.IsDefault
```

Missing or invalid ports fall back to `9100`. `IsDefault=true` selects the main
receipt template; a non-default printer uses the sub-order template. The test
branch must have no production printer records, including non-default records
that could be selected for categories.

The backend fetches `GetOrderRDLC` and returns one or more `PrintRecord`s. The
baseline test must use one default test printer with `IPAddress=127.0.0.1` and
`Port=19100`, and the test order must be in that branch.

### 2.4 Print intake vs. inline payload

The backend sends the SignalR event `Print(orderId, orderRDLC)`. The agent
deliberately ignores the inline `orderRDLC`, fetches the canonical payload from
`GetOrderRDLC`, downloads/uses the logo, and only then accepts a durable job.
Two-argument binding is therefore part of the live contract test.

### 2.5 Queue, retries, and status

- Accepted jobs persist the complete backend payload and logo before printing.
- The queue file is removed only after all records are printed, status-synced,
  and notification handling has been attempted.
- Printing uses raw TCP: a short empty probe connection and then a second
  connection carrying the ESC/POS document. There is no printer
  acknowledgement.
- A failed connection/print is retried with bounded backoff up to
  `MaxPrintAttempts`.
- A transport failure after bytes start is stored as `Ambiguous` and is **not**
  retried automatically. An operator may explicitly retry it, which can
  duplicate output.
- Status synchronization is order-wide, not per printer/document. It calls
  `POST Order/SetPrintedOrderItems` with the persisted `OrderRDLC`. The agent
  logs a success but does not prove which items a human saw on paper.
- Duplicate suppression is queue-based. A duplicate event while the same
  order's queue document exists is ignored. A duplicate arriving after the
  document is deleted can create a new job; there is no stable print-event ID
  and no exactly-once guarantee.
- There is no backend outbox. A Print event sent while the agent is offline is
  silently lost. Reconnect does not replay it.
- A successful default-printer print may trigger a best-effort WhatsApp document
  attempt when `CustomerPhone` is non-empty. Use a test number or an order with
  no phone.

## 3. Prerequisites and go/no-go gate

Complete `TestEnvironment/PrerequisiteChecklist.md` with the environment owner.
The following summary is the minimum gate:

| Prerequisite | Required for | Current status |
|---|---|---|
| Dedicated test backend URL | All live steps | **Missing** |
| Dedicated test branch/tenant | Isolation | **Missing** |
| Test agent email/password | Authentication | **Missing** |
| Test branch `PrintingAgentCode` | SignalR routing | **Missing** |
| Test branch default printer `127.0.0.1:19100` | Mock capture | **Missing** |
| Confirmation that no other test-branch printer points at production | Safety | **Missing** |
| Approved safe test-order path | Print trigger | **Missing** |
| Read-only status verifier / test token access | Status proof | **Missing** |
| Approved reconnect/restart window | Fault tests | **Missing** |
| Mock printer and isolated queue on the agent host | Local transport | **Available** |

If any of the first nine items is unavailable, do not start the live test.
Production is not a fallback. The exact information required from the
environment owner is listed in section 9.

## 4. Isolated setup

Use `TestEnvironment/README.md` and
`TestEnvironment/AppSettings.mock.example.json`. The short form is:

```powershell
$testRoot  = 'C:\ProgramData\RestoHub\PrintingAgentTest'
$agentDir  = Join-Path $testRoot 'Agent'
$queueDir  = Join-Path $testRoot 'PrintQueue'
$captureDir = Join-Path $testRoot 'MockPrinterCaptures'

New-Item -ItemType Directory -Force $agentDir, $queueDir, $captureDir | Out-Null
```

Copy the build output **without** copying a production `AppSettings.json` or
`AppAuth.json`. The test settings must be created from
`AppSettings.mock.example.json` inside the isolated agent directory. Verify all
RDLC files are next to `PrintingAgent.exe`.

Build and start the mock:

```powershell
dotnet build PrintingAgent.MockPrinter\PrintingAgent.MockPrinter.csproj -c Debug
.\PrintingAgent.MockPrinter\bin\Debug\net48\PrintingAgent.MockPrinter.exe `
    --port 19100 `
    --output $captureDir
```

Start the agent from the isolated directory:

```powershell
Start-Process `
    -FilePath (Join-Path $agentDir 'PrintingAgent.exe') `
    -WorkingDirectory $agentDir
```

Before creating the order, complete the printer safety gate:

1. Read the **test branch's** printer configuration through an authorized
   read-only test interface.
2. Confirm every printer row is test-only; the baseline default must be
   `127.0.0.1:19100`.
3. Confirm the backend returns this printer in `GetOrderRDLC` for the intended
   test branch/order. Do not assume the local settings control it.
4. If any production IP/port is present, stop. Do not create the order and do
   not start a print attempt.

## 5. Live execution procedure

Record a timestamp, test ID, test order ID, sanitized log lines, queue state,
capture filename/byte count, and backend status result for each step. Do not
record passwords, tokens, or encryption keys.

### L0 — Preflight

- [ ] Test backend URL and environment name confirmed as non-production.
- [ ] Test branch, test account, and exact `PrintingAgentCode` confirmed.
- [ ] Test branch printer mapping inspected; only the loopback test printer is
      present.
- [ ] Test order path and approved test data confirmed.
- [ ] Mock host is the same host as the agent; port `19100` is free.
- [ ] Test queue and capture directories are new/empty.
- [ ] Read-only status verifier is available.
- [ ] Expected result: all items checked. Otherwise **BLOCKED**.

### L1 — Start the mock

```powershell
# Use the isolated capture directory from section 4.
.\PrintingAgent.MockPrinter\bin\Debug\net48\PrintingAgent.MockPrinter.exe `
    --port 19100 `
    --output $captureDir
```

Record the listener line showing `127.0.0.1:19100`. Expected: mock stays running
and the capture directory is writable.

### L2 — Start the agent and log in

Start `PrintingAgent.exe` with `-WorkingDirectory $agentDir`. The queue starts
before login; confirm the log says:

```text
PrintQueue  Durable print queue started at '<test queue>'.
```

Log in with the dedicated test branch code and test agent account. Expected:
the main window enables Start; `AppAuth.json` is created only in `$agentDir`.
Do not use a copied production auth file.

### L3 — Connect and register

Click **Start**. Observe the SignalR log. Expected markers:

```text
SignalR  Connection established; registering the agent.
SignalR  Agent registered: Agent Registered, AgentCode = <test code>.
```

Record the displayed agent code with the secret value redacted if necessary.
This is not yet proof of routing; L5 is required.

### L4 — Create one authorized test order

Use the approved test-branch order path. Record only the test order ID and safe
metadata. Do not use a real customer order and do not create the order until the
agent is registered. The backend's normal order path automatically invokes
`PrintingHelper.SendToPrinter`; no backend source change is needed.

### L5 — Confirm the Print event

Expected log:

```text
SignalR  Print event received for order #<id>; queued for canonical payload retrieval. Inline payload was ignored.
```

If no event appears while the agent is registered and the test branch/printer
mapping is correct, stop and investigate the branch code/routing. Do not
"fix" the result by invoking a production hub or changing backend code.

### L6 — Confirm canonical payload retrieval

Expected markers:

```text
Intake  Order #<id>: fetching the canonical payload (attempt 1 of 6).
Intake  Order #<id>: canonical payload retrieved.
Intake  Order #<id>: payload contains <n> printable document(s).
```

Use the read-only `GET Order/GetOrderRDLC/{orderId}` with the authorized test
token if independent evidence is required. Verify the returned printer fields
are `127.0.0.1` and `19100` before continuing. Never print a payload that points
at a production printer.

### L7 — Confirm durable acceptance

Expected marker:

```text
PrintOrderAsync  Order #<id> accepted and persisted for <n> printer job(s).
```

Inspect the isolated queue directory while the job is active. Record the
sanitized file name and state (`Pending`, `Printing`, `Printed`, `Failed`, or
`Ambiguous`). The file may be removed quickly after successful status sync.

If the baseline workflow is too fast to observe the queue, use a separate
test-only failure run: stop the mock (with the verified loopback mapping), create
one test order, observe the failed/retained queue record, then restore the mock.
Do not use that failure run as evidence of successful printing.

### L8 — Capture raw output

Expected log:

```text
PrintQueue  Printing order #<id> on <test printer> (attempt 1).
PrintQueue  Order #<id> printed on <test printer>.
```

Inspect `$captureDir`. A normal agent print produces:

- one empty probe capture (zero bytes);
- one non-empty document capture;
- matching `.metadata.json` files.

Record the non-empty capture's filename, byte count, first bytes, and last bytes.
Expected ESC/POS envelope: starts with `1D 76 30 00` (GS v 0 raster) and ends
with `1D 56 00` (GS V cut). Verify
`PhysicalPrintConfirmed=false` in metadata (or the equivalent JSON field with
that value). Do not claim that paper was produced.

### L9 — Verify queue and status synchronization

Expected log:

```text
PrintQueue  Order #<id> printed items synced with the backend.
```

Use the authorized read-only status verifier (for example, `GetOrderRDLC` with
the test token) to confirm the expected `IsPrinted` state for the test order.
Do not call `SetPrintedOrderItems` manually to manufacture a pass. Record the
queue's final state and whether the queue document was removed only after status
success.

If status sync fails, the printed record must remain in the queue and no reprint
should occur. Follow fault scenario F7.

### L10 — Duplicate event check

Trigger a duplicate through an approved test mechanism. Preferred methods are a
test-only harness or the test environment's supported order update path; do not
alter backend source. Record:

- active-queue duplicate: expected ignored-duplicate log, no second document
  capture;
- duplicate after queue completion: expected possible reprint, because there is
  no stable event ID. Do not classify that limitation as a duplicate-pass.

Never claim exactly-once delivery.

### L11 — Collect evidence

Keep the `.bin` and `.metadata.json` files until review. Record the log
transcript before closing the agent. Capture sanitized queue state, backend
read-back, timestamps, and test order ID. Do not commit captures, queue payloads,
`AppAuth.json`, or credentials.

### L12 — Report

Classify the run as PASS, FAIL, or BLOCKED using section 8. A mock capture plus
a successful status POST is a **transport/status pass**, not physical-printing
proof. If any required live step was skipped, the run is not a live pass.

## 6. Fault scenarios

Run only with the isolated test branch and mock. Record expected versus actual;
never automatically reprint an ambiguous job.

| ID | Scenario | Safe setup | Expected result |
|---|---|---|---|
| F1 | Backend unavailable during startup | Isolated test settings pointing at an unavailable/non-production test endpoint; no test order | Login/SignalR fails; no order is accepted; a pre-existing pending test queue may still render and attempt printing, but status sync fails. Queue is retained. |
| F2 | SignalR disconnect and reconnect | Pause/stop the authorized test hub or network path, then restore | Agent logs disconnect/reconnecting; `Reconnected` re-registers. Events sent while disconnected are lost (no backend outbox and no reply). No automatic replay. |
| F3 | Invalid or missing order data | Trigger an approved invalid test order ID or test double; do not modify backend | Canonical fetch fails/returns no usable records; no document is accepted or printed; intake retries are bounded. |
| F4 | Printer connection refused | Keep the verified `127.0.0.1:19100` mapping but stop the mock (or use a closed test port) | Probe fails before document bytes; job becomes failed/retryable up to the configured limit; no capture; no physical output. Restore the mock only for an explicit test retry. |
| F5 | Connection dropped after transmission begins | Run mock with `--drop-after-bytes 1` or a larger value | Capture records the drop; client-side result depends on buffering. If the agent started writing, expect `Ambiguous`; no automatic reprint. Do not retry without operator review. |
| F6 | Agent restart with a persisted pending job | Create a test job with the mock stopped, then restart the agent; restore the mock if a retry is intended | Recovery logs the queued order. A `Pending` record retries; a `Printing` record recovered after a crash becomes `Ambiguous` and is not automatically retried. |
| F7 | Backend status-sync failure and recovery | Make the authorized test status endpoint unavailable after a successful mock print, then restore it | The `Printed` record remains, status retries with backoff, no reprint; after recovery the status succeeds and the queue document can be removed. |
| F8 | Duplicate Print event | Approved duplicate-event mechanism; see L10 | While the queue document exists, duplicate is ignored and produces no second capture. After completion, a duplicate can reprint; record the limitation. |
| F9 | Missing/invalid printer fields | Approved test payload or test branch data with empty/invalid port; no production printer | Missing/invalid port falls back to `9100`; absent IP fails before a write. Do not run this against a production printer. |

`AcceptDelay` is an application-level mock delay. It does not guarantee that the
agent's TCP probe times out; do not use it as a substitute for a firewall or
network-loss test.

## 7. Evidence template

Use one row per scenario. Keep secrets and raw customer data out of the report.

| Field | Value |
|---|---|
| Test ID / time (UTC) |  |
| Test order ID |  |
| Agent build/hash |  |
| Sanitized log lines |  |
| Queue file/state |  |
| Capture filename |  |
| Capture byte count |  |
| First/last bytes |  |
| Metadata `PhysicalPrintConfirmed` |  |
| Backend status read-back |  |
| Expected behavior |  |
| Actual behavior |  |
| Classification | PASS / FAIL / BLOCKED |
| Reason / follow-up |  |

## 8. Pass/fail/blocked criteria

A **live transport/status pass** requires all of the following:

- dedicated test branch, account, branch code, and test order actually used;
- SignalR registration confirmed and a real `Print` event received;
- canonical payload fetched and verified to target the loopback test printer;
- durable acceptance observed;
- non-empty capture with the expected ESC/POS envelope;
- metadata shows `PhysicalPrintConfirmed=false`;
- status read-back confirms the backend result;
- no production data, printer, or endpoint touched.

A **physical-print pass** additionally requires direct observation at a test
printer. It is not available from this mock. A **fail** is any skipped required
step, a backend/status result that was not observed, a production contact, or a
claim of physical printing without an observed test print.

## 9. Current results and blockers

### Automated/local evidence

- Full suite: `61` passed, `0` failed, `0` skipped via
  `dotnet test PrintingAgent.sln -c Debug --no-restore`.
- Build: `dotnet build PrintingAgent.sln -c Debug --no-restore` succeeded with
  `0` errors and `2` `NU1603` warnings.
- Mock/transport/pipeline subset: `9` passed.
- Standalone mock smoke check: a 7-byte stream was captured byte-for-byte on a
  loopback port; metadata reported `PhysicalPrintConfirmed=false`.

These are automated/mock evidence only. They do not prove live backend behavior
or physical output.

### Live evidence

All live IDs L0-L12 and fault IDs F1-F9 are **BLOCKED / NOT EXECUTED** because:

1. No dedicated test backend URL was provided; production must not be used.
2. No dedicated test agent account or exact test-branch `PrintingAgentCode` was
   provided.
3. No test branch, test-order path, or test printer mapping to
   `127.0.0.1:19100` was provided.
4. No authorized read-only status verifier or test token access was provided.
5. No approved window or test harness exists for reconnect, restart, duplicate,
   or status-failure scenarios.

No authenticated request was sent to the deployed backend. No production
credentials, branch, printer, order, or queue was accessed.

### Information required from the environment owner

Provide through an approved secret channel, not in this repository:

- test backend base URL and environment name;
- dedicated test branch/tenant ID and branch name;
- the branch's exact `PrintingAgentCode`;
- dedicated test agent email/password;
- confirmation that **all** test-branch printer records are test-only, with the
  default at `127.0.0.1:19100`;
- an approved test-order path and one safe test order (no real customer data);
- read-only status access/token or an approved verifier;
- an approved window and method for disconnect/reconnect/restart testing;
- a test-safe WhatsApp destination or an order with no phone;
- cleanup owner and approved cleanup procedure.

## 10. Remaining production risks

- No printer acknowledgement: a successful TCP write can still mean no paper,
  no cut, or a printer fault.
- No exactly-once guarantee: duplicate suppression is queue-based; a duplicate
  after queue completion can print again.
- No backend outbox or offline replay: orders created during an agent outage are
  silently lost.
- Ambiguous outcomes require operator judgment; a manual retry can duplicate
  physical output.
- Status is order-wide, not per document, so it cannot prove the state of every
  item or printer.
- The SignalR hub registration is not strongly authenticated. Production
  isolation is a deployment control, not a protocol guarantee.
- `AppAuth.json` and login values are stored in plaintext locally.
- Logs are in-memory and can be lost when the agent closes.
- A test agent account or branch code error may authenticate but fail routing;
  verify registration plus an actual Print event, not login alone.
- Test branch printers must be audited as a whole; an overlooked non-default
  mapping could send test output elsewhere.

## 11. Next actions

1. Obtain the section 9 inputs and complete
   `TestEnvironment/PrerequisiteChecklist.md`.
2. Run L0-L12 once with one test order, then repeat under fault conditions F1-F9
   in the approved window.
3. Store sanitized evidence in the report; retain captures and queue observations
   until review; clean up only the isolated test resources.
4. If a physical test printer becomes available, repeat the live matrix against
   that isolated printer and record direct paper observations separately.
5. Leave live and physical results marked **BLOCKED/NOT EXECUTED** until actual
   evidence exists.
