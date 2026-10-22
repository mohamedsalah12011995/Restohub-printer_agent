# Isolated test environment

This folder contains templates only. It must not be used as a production agent
configuration directory.

Before any live run, complete
[`PrerequisiteChecklist.md`](PrerequisiteChecklist.md) with the environment
owner. The detailed Phase 2 procedure, fault scenarios, and evidence format are
in [`docs/LiveBackendIntegrationTest.md`](../docs/LiveBackendIntegrationTest.md).

**Go/no-go gate:** if the dedicated test backend, test branch, test agent
account, exact branch printing code, loopback printer mapping, test-order path,
or read-only status verifier is missing, stop. Do not substitute production.

## What must be isolated

| Item | Test-only value | Production value |
|---|---|---|
| Agent folder | A copied build output under a test directory | The restaurant server deployment |
| Queue | A new empty test queue directory | The existing `PrintQueue` |
| Backend branch | A dedicated test branch | Any real restaurant branch |
| Printer mapping | Test branch printer points to `127.0.0.1:19100` | Real printer IP/port |
| Account | Dedicated test agent account | Shared production account |
| Orders | One test order only | Real customer orders |
| WhatsApp | Test endpoint or harmless logged failure | Real customer number |

Do not copy or commit a real `AppAuth.json`. Do not modify production printer
settings. If a dedicated test branch and test printer mapping are unavailable,
the live test is blocked; do not redirect a production branch to the mock.

## 1. Create a test working directory

Example:

```powershell
$testRoot = 'C:\ProgramData\RestoHub\PrintingAgentTest'
$agentDir = Join-Path $testRoot 'Agent'
$queueDir = Join-Path $testRoot 'PrintQueue'
$captureDir = Join-Path $testRoot 'MockPrinterCaptures'

New-Item -ItemType Directory -Force $agentDir, $queueDir, $captureDir | Out-Null
Copy-Item '.\PrintingAgent\bin\Debug\net48\*' $agentDir -Recurse `
    -Exclude 'AppSettings.json', 'AppAuth.json'
```

The RDLC files must be next to `PrintingAgent.exe`. The build output normally
contains `OrderReceipt.rdlc`, `DineInReceipt.rdlc`, `DriveThruReceipt.rdlc`, and
`SubOrderReceipt.rdlc`; verify them before starting.

Do not copy the production `AppSettings.json` or `AppAuth.json` from a real
deployment. If either file was copied accidentally, remove it from the isolated
test directory before starting and create the test configuration from the
template. Do not overwrite `PrintingAgent/bin` or its tracked build artifacts.

## 2. Create the test agent settings

Copy `AppSettings.mock.example.json` to the test agent directory as
`AppSettings.json` and replace every placeholder:

- `ServerURL`: the dedicated test backend URL, including the trailing `/`;
- `QueueDirectory`: the new test queue path (absolute is recommended);
- `MaxPrintAttempts`: keep `5` unless the test specifically needs another
  bounded value.

The API paths are the existing contract and must not be changed for the test:

```text
Auth/login/printingAgent
Order/GetOrderRDLC/{orderId}
Order/SetPrintedOrderItems
```

`SignalrURL` remains `PrintingHub`. The agent uses the existing SignalR and TCP
9100 architecture; this test adds no listener to the agent and opens no new
inbound port.

The test branch printing code must be the branch's exact `PrintingAgentCode`
(the encrypted branch identifier used by the backend for SignalR routing). A
different code can still authenticate because the login endpoint does not
enforce branch membership, but the agent will not receive the test branch's
`Print` events. Verify routing with a real test `Print` event, not login success
alone.

## 3. Configure the test branch printer

The agent does not read printer IP addresses from `AppSettings.json`. The
backend payload supplies:

```json
"Printer": {
  "Id": 999,
  "Name": "Mock test printer",
  "IPAddress": "127.0.0.1",
  "Port": "19100",
  "IsDefault": true,
  "BranchId": 999
}
```

`IsDefault=true` selects the main receipt template. A non-default printer uses
`SubOrderReceipt.rdlc` and receives only items whose `IsPrinted` flag is false.
Both the mock printer and the agent must run on the same test host for loopback
to work.

Inspect **every** printer row for the test branch, not only the default row. A
non-default production printer could receive test output if its categories match
the test order. If any production IP/port is present, the live test is blocked.
Setting a printer IP in `AppSettings.json` has no effect on this selection.

## 4. Start the mock and the agent

```powershell
.\PrintingAgent.MockPrinter\bin\Debug\net48\PrintingAgent.MockPrinter.exe `
    --port 19100 `
    --output 'C:\ProgramData\RestoHub\PrintingAgentTest\MockPrinterCaptures'

Start-Process `
    -FilePath (Join-Path $agentDir 'PrintingAgent.exe') `
    -WorkingDirectory $agentDir
```

Use the agent login window with the dedicated test branch printing code and
test account, not production credentials. The login writes `AppAuth.json` into
the test agent directory. Click **Start** and confirm the agent registers.
Registration alone is not routing proof; wait for a real `Print` event.

Generate or deliver one test order through the test branch. Observe the agent's
Log window and the capture directory. Do not use a real customer order. If the
Print event does not arrive despite registration, stop and investigate the exact
branch code and test branch mapping; do not lower the test to a production
substitute.

The agent log is in-memory. Record the log text before closing the agent. Verify
the backend's printed state through an authorized read-only test interface; do
not call the status endpoint manually to create a pass.

## 5. Shutdown and cleanup

1. Stop the agent through its normal window/Stop control.
2. Stop the mock with `Ctrl+C`.
3. Keep the capture files as evidence until the result has been recorded.
4. Delete only the isolated test queue and capture files; never delete the
   repository's tracked `PrintingAgent/bin` or `PrintingAgent/obj`.
5. Remove the test agent directory and test branch printer mapping according to
   the test branch's normal cleanup procedure.
6. Do not change or reset the repository working tree during cleanup.

See `docs/MockPrinterTesting.md` for the test matrix and expected log markers,
and `docs/LiveBackendIntegrationTest.md` for the Phase 2 live procedure, fault
scenarios, evidence template, and current blocked status. The distinction between
automated, mock-transport, live-backend, and physical-printer evidence must be
preserved in every report.

## 6. Phase 2 tooling: isolated setup and fail-closed validation

### 6.1 Create the isolated test structure on demand

```powershell
powershell -ExecutionPolicy Bypass -File .\TestEnvironment\New-TestAgentDirectory.ps1 `
    -TestRoot 'C:\ProgramData\RestoHub\PrintingAgentTest'
```

The script creates only test-local directories:

- `Agent` — copy of the build output **without** `AppSettings.json`,
  `AppAuth.json`, and **without** any queue content;
- `PrintQueue` — a new, empty durable queue (isolation requirement E2);
- `MockPrinterCaptures` — capture target for the mock printer.

It then writes `Agent\AppSettings.json` from `AppSettings.mock.example.json`
with `QueueDirectory` patched to the isolated path and `ServerURL` still left
as the `<TEST_BACKEND_HOST>` placeholder. The placeholder is intentional:
the agent cannot start against any environment until the owner-supplied
test URL replaces it. The script verifies the four RDLC receipt templates
and aborts when they are missing; it never starts processes and never
touches production or repository paths. Rerunning against an existing test
root aborts; queues are never merged or deleted.

### 6.2 Fail-closed read-only validation (run before every attempt)

```powershell
powershell -ExecutionPolicy Bypass -File .\TestEnvironment\Validate-TestSettings.ps1 `
    -SettingsJson 'C:\ProgramData\RestoHub\PrintingAgentTest\Agent\AppSettings.json' `
    -AuthJson     'C:\ProgramData\RestoHub\PrintingAgentTest\Agent\AppAuth.json' `
    -CaptureDir   'C:\ProgramData\RestoHub\PrintingAgentTest\MockPrinterCaptures' `
    -ExpectedPrinterJson 'C:\ProgramData\RestoHub\PrintingAgentTest\Agent\ExpectedPrinter.json'
```

The validator is strictly read-only (no secrets printed, no API calls, no
writes, no processes). It enforces:

- test settings exist outside the repository build output and outside the
  documented production agent installation;
- the fixed API contract paths are exactly
  `PrintingHub`, `Auth/login/printingAgent`, `Order/GetOrderRDLC`,
  `Order/SetPrintedOrderItems` (the environment is selected **only** by
  `ServerURL`);
- `ServerURL` is absolute, ends with `/`, contains no remaining placeholder,
  and is **not** on the known-production blocklist;
- **fail-closed backend identification**: unless the exact test backend host
  is recorded by the environment owner in
  [`AllowedTestHosts.txt`](AllowedTestHosts.txt), validation fails. Empty or
  missing allowlist = blocked. Nothing falls back silently to production;
- `QueueDirectory` is absolute, outside the repository, distinct from the
  documented production queue `C:\ProgramData\RestoHub\PrintingAgent\PrintQueue`,
  and does not already contain job documents or a stale `.printing-agent.lock`;
- the capture directory is absolute, outside the tracked build output, and
  distinct from the queue directory;
- `AppAuth.json` exists in the test agent directory with all credential
  fields present (structure only — no values are ever printed), and, when it
  sits inside the repository, that `.gitignore` covers it;
- the operator-intent file `expected-printer.example.json` (copied as
  `ExpectedPrinter.json`) targets exactly `127.0.0.1:19100`.

Exit codes: `0` pass, `1` at least one mandatory check failed, `2` internal
error or misuse — both treated as fail-closed. The validator cannot confirm
backend-side facts (test database/tenant/branch, the full printer-row audit,
the approved test-order path, the read-only status verifier). Those remain
checklist items A2/C1–C7/D1–D7 with owner sign-off.

### 6.3 Credential-file handling

`AppAuth.json` contains plaintext password and token and was previously
committed to git history (`e389f01`). Phase 2 added `.gitignore` rules and
untracked the repository copy while preserving the local working file. The
historical copy still exists, so **credential rotation by the system owner
remains required**. Full findings, verification commands, and standing rules:
[`../docs/CredentialFileRisk.md`](../docs/CredentialFileRisk.md).

### 6.4 Production prohibition (restated)

This structure exists for exactly one authorized test order against a
dedicated test backend/branch. Using the deployed/production backend,
credentials, tenants, branches, printer mappings, or orders is prohibited;
if the test backend cannot be positively identified, every validation and
every live step fails closed — the test is blocked, not downgraded.
