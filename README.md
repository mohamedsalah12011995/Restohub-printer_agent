# RestoHub Local Printing Agent

`PrintingAgent` is a Windows Forms agent that runs on the restaurant's internal server and prints receipts to ESC/POS network printers.

## Runtime architecture

The existing cloud-to-agent transport is preserved:

1. The backend sends a `Print` SignalR event containing the order ID and an optional `OrderRDLC` payload. The agent ignores the inline payload and fetches the canonical payload from `Order/GetOrderRDLC`.
2. The agent downloads the complete print payload from `Order/GetOrderRDLC`.
3. The agent downloads and stores the branch logo bytes referenced by the payload.
4. The complete payload and logo are written atomically to a local durable queue. If the payload has no logo URL or the logo cannot be downloaded, the order is still queued with a transparent placeholder; download failures are logged.
5. A local worker renders the RDLC report to EMF, converts it to ESC/POS raster data, and sends it directly to the printer over TCP (normally port 9100).
6. After a successful print, the agent updates the backend's printed-item status. If that call fails, it is retried independently and the order is **not** printed again.

The agent does not expose an HTTP listener, does not accept connections from employee computers, and is not exposed to the public internet. It uses the existing outbound SignalR/HTTP connection and the existing direct TCP printer transport; no local printer driver is required for network printing.

## Durable print queue

Accepted jobs are stored as one JSON document per order in:

```
<agent working directory>\PrintQueue
```

The directory is created automatically. Each document contains:

- the order ID and agent/branch code;
- the complete `PrintRecord` payload for every printer;
- a stable per-document key derived from the printer and receipt kind (default or sub receipt);
- the logo bytes needed to render the receipt offline (or a transparent placeholder if there is no logo URL or the download failed);
- per-printer print state, attempt counts, retry times and errors;
- backend status-sync state and post-print notification state.

Writes use a temporary file, `Flush(true)`, then `File.Move` for a new document or `File.Replace` for an update (both atomic renames on NTFS). A process crash therefore leaves either the complete old document or the complete new document, never a half-written one. Before loading anything, the store writes and replaces a tiny probe file; if the volume cannot perform an atomic replace, startup fails instead of accepting jobs it cannot update safely. Temporary files left by an interrupted write are removed on the next startup. On startup the worker:

- loads every queue document;
- converts a record interrupted mid-print to `Ambiguous` instead of automatically reprinting it;
- immediately processes pending jobs;
- retries backed-up printed-item status updates without reprinting;
- surfaces retained final failures and ambiguous outcomes in the local Log window, including after a restart;
- moves malformed/corrupt documents to `PrintQueue\corrupt` and continues with the remaining queue; a document that cannot be read at all (permissions or an external lock) fails startup instead of being silently moved aside.

Completed jobs are deleted only after printing, notification handling, and backend status synchronization have all completed. A job with a failed or ambiguous printer document is retained until that document is explicitly resolved. A prolonged status-API outage therefore retains completed payloads (including logos) until synchronization succeeds; monitor free disk space on the queue volume during such an outage.

Printing is batched ahead of post-print work. Due recovered jobs are printed first; notifications and backend status updates are attempted afterwards. The status pass stops at the first failure and schedules that record for a later retry, so a long offline status backlog does not hold up the current print batch.

### Per-document retry

Each persisted record has a stable document identity (`printer ID + default/sub receipt`), not just an order-wide identity. If the main receipt prints but a sub-printer fails:

- the successful record stays `Printed` and is never sent to a printer again;
- the failed record can be retried from the agent's Log window;
- an automatic duplicate SignalR notification is still ignored;
- an explicit retry resets only the failed/ambiguous document and reuses its already-persisted payload and logo.

An accepted document does not need `GetOrderRDLC` again for retry, so it works offline and even when the backend has already marked those items printed after another receipt's status sync. A failure that happened before acceptance (for example the initial payload fetch failed) has no local document; its Log action goes through the normal backend re-fetch path. If an accepted record is no longer present in the local queue (for example because the queue directory was manually cleared), the agent does not fabricate a receipt; the operator must use a backend reprint/re-delivery path.

### Ambiguous print outcomes

A record is persisted as `Printing` before any bytes are sent. If the agent crashes before it can persist the result, the next startup marks the record `Ambiguous`. The same state is used when the ESC/POS transport fails after it began writing bytes.

`Ambiguous` is never retried automatically because the physical receipt may already exist. The Log window offers two explicit resolutions after the operator checks the printer:

- **Yes: mark printed without reprinting.** The record becomes `Printed`, and normal backend status synchronization and best-effort WhatsApp notification proceed.
- **No: reprint.** Only the selected failed/ambiguous document is reset to `Pending`; documents already confirmed printed are left untouched. This may create a duplicate receipt and is an explicit operator decision.

A crash can also occur after a successful send but before the final `Printed` state is persisted. That transition is treated conservatively as ambiguous; the agent does not silently reprint it.

Printing remains **at-least-once**, not exactly-once. Exactly-once physical printing would require printer-side transaction or acknowledgement support that the current ESC/POS path does not provide.

### Configuration

The existing `AppSettings.json` is unchanged. Two optional fields may be added:

```json
{
  "ServerURL": "https://backend.example/",
  "SignalrURL": "PrintingHub",
  "AuthAPI": "Auth/login/printingAgent",
  "GetOrderRecipeAPI": "Order/GetOrderRDLC",
  "UpdateOrderPrintingStatusAPI": "Order/SetPrintedOrderItems",
  "WhatsAppSendMessageAPI": "OTP/SendDocument",
  "WhatsAppSendDocumentAPI": "OTP/SendDocumentForm",
  "QueueDirectory": "PrintQueue",
  "MaxPrintAttempts": 5
}
```

- `QueueDirectory` is optional. A relative path is resolved against the agent's working directory. The default is `PrintQueue`.
- `MaxPrintAttempts` is optional and defaults to `5`. It limits attempts to deliver one printer document; backend status synchronization has its own retry budget.

Print retries use a 5s, 10s, 20s, ... backoff capped at 300s. Status synchronization uses a 15s, 30s, 60s, ... backoff capped at 600s for the first 20 attempts. After that budget is exhausted it is not abandoned: it degrades to a low-frequency retry every hour, with the retry state persisted across restarts. Status retries never cause a successfully printed record to print again.

The working directory must remain writable and must contain the agent folder, because the existing `AppSettings.json` and `AppAuth.json` files are also resolved from it.

### Deployment notes

- Acquire the queue directory lock before loading jobs. A file named `.printing-agent.lock` is held with `FileShare.None` for the lifetime of the process. A second agent using the same queue directory shows an error and exits instead of processing the queue concurrently.
- Run exactly one agent instance per restaurant server/branch. The lock protects one queue directory; separate queue directories do not make multiple agents on the same branch safe, because both would consume the same `Print` notifications.
- The queue must be on a local NTFS volume that supports atomic `File.Replace`. The agent deliberately does not fall back to a non-atomic overwrite, probes the capability at startup, and closes rather than accepting orders it cannot persist safely.
- The four RDLC files under `PrintingAgent/RDLC` must be present next to `PrintingAgent.exe`, because the existing renderer resolves `OrderReceipt.rdlc`, `DineInReceipt.rdlc`, `DriveThruReceipt.rdlc` and `SubOrderReceipt.rdlc` from the working directory. This deployment requirement is unchanged from the existing agent.
- Set `QueueDirectory` to a persistent writable location if the deployment process replaces the agent folder during upgrades. A location outside the deployment folder (for example `C:\ProgramData\RestoHub\PrintingAgent\PrintQueue`) prevents pending jobs from being removed by a deployment.
- The account running the agent needs modify permission on the queue directory. The queue documents contain order and customer data; protect the directory with the same server access controls used for `AppAuth.json`.
- The **Stop** button disconnects the SignalR connection. It does not delete or disable the local queue. Use **Pause** to pause local printing; **Continue** wakes the queue immediately.

## Offline behavior

| Scenario | Supported? | Notes |
|---|---|---|
| Internet lost after the agent fetched and persisted an order | Yes | Rendering, ESC/POS conversion and printer TCP delivery are local. Backend status sync is retried later. |
| Agent restarts while the internet is still down | Yes | Persisted pending jobs are recovered and printed. Interrupted jobs become `Ambiguous` and require an operator decision. The local queue starts before the cloud login dialog. |
| Backend status update fails after a successful print | Yes, print succeeds | The job remains `Printed` with `StatusSynced=false`; only the status update is retried. After 20 fast attempts it retries hourly. |
| Printer temporarily unreachable before bytes are sent | Retried | Exponential backoff up to `MaxPrintAttempts`; after that the record is `Failed` and retained for explicit retry. |
| Transport fails after bytes may have been sent | Requires operator decision | Record becomes `Ambiguous`; it is never retried automatically. Resolve it in Log. |
| New order created only in the cloud while the agent is offline | No | SignalR does not queue messages for a disconnected client. The current backend keeps only an in-memory online-agent map and has no print-event outbox/replay, so the order must reach the agent again (for example a reprint, or a backend outbox after a backend change). |
| Full offline POS operation | Not implemented | This change is limited to durable local printing of orders already delivered to the agent. |
| No internet and no local backend access for the first payload fetch | No | An order is durable only after its complete payload has been fetched and stored. A logo failure does not discard the order; it is replaced by a transparent placeholder and logged. |

WhatsApp document delivery remains best effort. It is triggered once per default-printer receipt, but a failure does not cause the order to be printed again and is not retried independently. A recovered job can print before the login dialog has supplied an authenticated session; in that case the WhatsApp attempt may fail, which is accepted under the best-effort policy. A manually resolved ambiguous default receipt still attempts WhatsApp once because a physical print is assumed.

## Security

- `AppSettings.json`, `AppAuth.json` and the print queue stay on the internal server.
- The agent still authenticates to the backend and uses the branch printing code when registering with the existing hub.
- No new inbound network port or public endpoint was added.
- Printer traffic is the existing direct TCP connection from the agent to the configured printer.

Phase 2 additions (credential tracking and test isolation):

- `AppAuth.json` holds plaintext credentials and is written at runtime into
  the current directory. It was previously committed to git history. The
  `.gitignore` now excludes it by name, and the repository copy was untracked
  (`git rm --cached`) while keeping the local file. The historical commit
  still contains the credential, so **rotation by the system owner remains
  required** — see `docs/CredentialFileRisk.md`.
- New copies of `AppSettings.json` are also gitignored (pre-existing tracked
  copy pending owner decision; configuration is not a source asset).
- The isolated test environment is set up and validated fail-closed by
  `TestEnvironment/New-TestAgentDirectory.ps1` and
  `TestEnvironment/Validate-TestSettings.ps1`: test backend hosts must be
  owner-recorded in `TestEnvironment/AllowedTestHosts.txt`, the deployed
  production host is blocklisted, and nothing may silently fall back to
  production. See `TestEnvironment/README.md` §6.

## Build and test

Requirements: Windows, .NET Framework 4.8, and a .NET SDK capable of building `net48` projects.

```powershell
dotnet build PrintingAgent.sln -c Debug
dotnet test PrintingAgent.sln -c Debug
```

The test project covers:

- atomic persistence and reload of accepted jobs;
- orphaned temporary-write cleanup;
- recovery of an interrupted print as `Ambiguous` without automatic reprinting;
- explicit resolution of an ambiguous print as printed without bytes being resent;
- explicit retry of an ambiguous print;
- duplicate-notification suppression after partial completion;
- corrupt queue document quarantine;
- retry timing and maximum print attempts;
- offline printing followed by status-sync recovery without reprinting;
- restart recovery without reprinting an already printed record;
- a failing status sync not blocking the printing of other queued orders, and not starving later due status updates;
- one printer succeeding while another fails, including retry only of the failed document;
- restart after one document succeeded and another failed, re-surfacing the retained failure and retrying only the failed document;
- status-sync budget exhaustion followed by hourly recovery without reprinting;
- concurrent queue accepts, state-transition claim protection, and queue-directory single-instance locking;
- retry backoff caps;
- pause/resume behavior;
- optional queue configuration deserialization;
- a real SignalR JSON handshake and invocation dispatch through an in-process transport, including two-argument `Print`, null inline payload, rejection of a one-argument invocation, and handler survival after reconnect;
- SignalR binding failures being visible through the agent's warning/error log sink;
- logo byte downloads requesting `Accept: */*` independently of the JSON API client, with non-success responses failing so the placeholder fallback can run.

The automated tests use fake printer and backend-status clients and an in-process SignalR transport. They verify queue, recovery, retry, and wire-contract behavior; they do not exercise the real backend, a physical printer, or the WinForms UI. The current backend sends a two-argument `Print(orderId, optionalOrderRDLC)` message, so the agent handler signature must remain aligned with that wire contract. The real ESC/POS rendering and TCP transport are the existing `NetworkRDLCPrinter` implementation and were not replaced. Physical-printer behavior has not been verified against real hardware.

The repository's existing `PrintingAgent/obj` and `PrintingAgent/bin` files are build artifacts and are left in place; the agent's runtime queue directory is excluded from source control.

### Testing without a physical printer

`PrintingAgent.MockPrinter` is a test-only loopback TCP capture server. It
exercises the real RDLC/EMF/ESC-POS rendering and `NetworkRDLCPrinter` TCP path
without a physical printer, but a captured byte stream is not proof of physical
printing. It must be used only with an isolated test branch and test order. See
`docs/MockPrinterTesting.md` and `TestEnvironment/README.md` for the safety
boundary, test matrix, and expected evidence.

## Backend and dashboard changes

No backend or dashboard change is required for the local durable queue behavior described above.

The existing SignalR and status contracts remain compatible. The backend sends `Print(orderId, optionalOrderRDLC)`; the agent registers both arguments, ignores the inline payload, fetches `GetOrderRDLC`, and posts `SetPrintedOrderItems` after each successful print. The local Log window provides manual resolution for failed and ambiguous documents, and status synchronization recovers automatically after its fast retry budget.

Full offline delivery, event-level duplicate suppression, and per-document status correctness still require the backend changes below.

Remaining integration limitations, outside this change:

- If the local queue document was deleted or manually removed, a later duplicate notification for that fully completed order cannot be distinguished from a new reprint without a backend event ID. The current backend can re-send `Print` when an order transitions to `Processing`, so this can happen in normal operation. The smallest required backend change is to send a stable delivery/event ID with the SignalR message and reject reuse of an already-delivered event ID; a legitimate reprint must carry a new event ID.
- Add a backend outbox or delivery acknowledgement so an order created while the agent is disconnected can be re-delivered automatically.
- `SetPrintedOrderItems` receives the receipt payload, not a printer/document identity, and marks every posted order item `IsPrinted=true`. A default receipt payload includes items that also belong to a sub receipt, so a successful default sync can mark items printed even when the sub receipt failed. The local queue remains authoritative for retries. The smallest integration improvement is a per-document status contract (printer/document identity plus the affected item IDs) instead of an order-wide `IsPrinted` update.
- Expose queue state, ambiguous jobs, and a manual reprint action in the dashboard.
- A backend re-delivery/reprint contract is still required if the local queue is lost, because the agent deliberately does not store completed order payloads indefinitely.
- To replace a stale persisted payload, stop the agent and move the corresponding `job-*.json` file out of the queue. A new backend notification for that order is intentionally ignored while any queue document exists, and manual retry reuses the stored payload.
