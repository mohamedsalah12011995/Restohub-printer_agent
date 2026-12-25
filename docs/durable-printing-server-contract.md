# Durable printing — required server contract

This is the contract the Printer Agent sends/expects. Backend durable
printing was implemented locally but **not pushed** (GitHub HTTP 429 at the
time); do not retry that push from the Agent task. Every **must** below must
be implemented and tested in Backend on Test before durable cutover. Agent
code alone does not prove Backend behavior, exactly-once printing, or that
physical paper exited a printer.

## Common rules

- Base path: `api/PrintJobs`. JSON is camelCase. Times are UTC ISO-8601.
- Every authenticated call (`claim`, `ack`, `lease/renew`, `heartbeat`)
  sends staff JWT in `Authorization: Bearer …` **and** `agentCode` in the
  body. When paired it also sends `deviceId` + `deviceCredential`.
  `agentCode` is required in claim too, not only ACK/heartbeat.
- Server derives company/branch/department/printer scope from verified
  staff/device identity. It must not trust scope IDs from the agent body.
- A paired device may claim only its allowed branch/printers/departments.
- **Clock skew:** claim, ACK, renew, and heartbeat responses include
  `serverTimeUtc`. The agent computes `offset = serverTimeUtc - deviceUtc`
  (rejecting offsets over 24h) and evaluates `leaseExpiresAtUtc` against
  estimated server time, never raw device time. A device clock ahead of the
  server must not supersede valid leases in a claim/supersede loop.

## Claim

`POST api/PrintJobs/claim`

Request:

```json
{ "maxJobs": 10, "agentCode": "…", "deviceId": "…", "deviceCredential": "…" }
```

Response `200`:

```json
{
  "jobs": [{
    "id": 123, "orderId": 456, "companyId": 1, "branchId": 2,
    "departmentId": 3, "printerId": 4, "copyNumber": 1,
    "reason": "OrderCreated", "priority": 10, "status": "Claimed",
    "attemptCount": 1, "printAttemptId": "attempt-guid",
    "leaseToken": "opaque", "leaseExpiresAtUtc": "2026-12-25T20:00:00Z",
    "createdAtUtc": "2026-12-25T19:58:00Z",
    "idempotencyKey": "order:456:printer:4:copy:1:v1",
    "serverTimeUtc": "2026-12-25T19:58:05Z"
  }],
  "serverTimeUtc": "2026-12-25T19:58:05Z"
}
```

- Claim is atomic: two agents/devices cannot claim the same job/attempt.
- Every claim/reissue creates a **new `printAttemptId`**. The agent resets
  `PaperStarted` and all attempt-scoped progress when it changes.
- Priority order: higher `priority` first, then department/printer, then
  oldest `createdAtUtc`.
- Replacement-device pairing must fence/revoke the old device for that
  branch/printer scope, or explicitly allow multiple devices with atomic
  claim still preventing duplicates.

## Lease duration, renewal, attempts, dead-letter

- **Lease duration: 120 seconds** from claim/renew (server time).
- Agent renews during printing when about **40 seconds** remain, checking
  every **30 seconds** (and sooner for short leases). Renewal is
  `POST api/PrintJobs/{id}/lease/renew` with
  `{leaseToken, printAttemptId, agentCode, deviceId, deviceCredential}` and
  returns the full job object above with new `leaseExpiresAtUtc` and
  `serverTimeUtc`. Stale lease/attempt = **409**, no mutation.
- **Max attempts: 5** automatic attempts. `Failed` (no byte written) uses
  backoff **5s, 15s, 30s, 60s**, then the job becomes `DeadLetter`.
- Paper-started attempts **never** auto-retry or auto-reclaim, regardless of
  attempt count; they become server-visible `Ambiguous` for an operator.

## ACK stages and response

`POST api/PrintJobs/{id}/ack`

Request:

```json
{
  "leaseToken": "opaque", "stage": "PaperStarted",
  "printAttemptId": "attempt-guid", "paperStarted": true,
  "error": null, "agentCode": "…",
  "deviceId": "…", "deviceCredential": "…"
}
```

Response `200` (the agent branches on `status`):

```json
{ "id": 123, "status": "Printing", "serverTimeUtc": "2026-12-25T19:58:06Z" }
```

`status` is one of `Claimed|Received|Printing|Spooled|Printed|Failed|
Returned|Ambiguous|DeadLetter`. When a `Failed` ACK exhausts attempts the
server returns `{ "id": "job-guid", "status": "DeadLetter", "serverTimeUtc": … }`.
The agent does not retry it and retains the local DeadLetter record for
30 days for audit, then prunes it; unresolved Ambiguous is never pruned.

Stages in order: `Received` → `Printing` (`paperStarted=false`) →
**`PaperStarted`** (`paperStarted=true`, sent from inside the agent's
paper-started marker after the local queue flush and **before the first
printer byte**) → `Spooled` → `Printed`. Terminal/operator stages:
`Failed`, `Returned`.

- The agent writes **no byte** until the `PaperStarted` ACK is accepted.
  `PaperStarted` 409 ⇒ no byte, job superseded locally. Other PaperStarted
  ACK failure ⇒ no byte, job held `Ambiguous` for operator resolution.
- **Stale lease/attempt = HTTP 409 at every stage**, including `Printed`,
  `PaperStarted`, and lease renewal. A 409 must not mutate the job.
- **`Printed` is idempotent** for the same job + `printAttemptId`: repeating
  it after ACK loss returns `200 {status:"Printed"}` and creates no copy.
- `Failed` means **no byte was written**. Server must reject/quarantine
  `Failed` with `paperStarted=true`; it must not schedule automatic retry.
- Once `PaperStarted`/`Spooled` is accepted, lease expiry alone must not
  make the job claimable. It becomes `Ambiguous` requiring operator action.
- `Returned` is an explicit audited operator decision. Response:
  `200 { "id": 123, "status": "Returned", "serverTimeUtc": … }`. The job
  keeps the **same job `id`** when reissued; reissue assigns a new
  `printAttemptId`, new lease, and an audit record (operator, note, prior
  attempt). It must not create a duplicate job row for the same copy.
- Operator mark-printed uses `Printed` with saved lease/attempt + audit
  note. Stale lease ⇒ 409, job stays Ambiguous, never auto-reprints.
- Operator **retry-no-paper** (Ambiguous with `paperStarted=false`) is an
  agent-local audited action: it renews the lease first (409 ⇒ stays
  Ambiguous), then reprints the **same attempt** once. It does not depend
  on `Returned`. It is refused when `paperStarted=true`.

## Heartbeat

`POST api/PrintJobs/heartbeat`

Request:

```json
{ "printerStatuses": { "4": "SocketAccepted" }, "agentCode": "…",
  "deviceId": "…", "deviceCredential": "…" }
```

Response `200`:

```json
{ "pendingCount": 2, "branchId": 2, "serverTimeUtc": "2026-12-25T19:58:05Z" }
```

`serverTimeUtc` is mandatory; the agent uses it for the clock offset above.
Heartbeat runs independently of printing so a hung printer cannot silence it.

## Pair / re-pair

`POST api/PrintJobs/devices/pair` (anonymous; pairing code is the secret)

Request — note the agent never sends an existing device credential here:

```json
{ "pairingCode": "one-time", "deviceName": "POS-1", "agentCode": "…" }
```

Response `200` (credential shown once, stored hashed server-side):

```json
{
  "deviceId": "device-guid", "deviceCredential": "shown-once",
  "companyId": 1, "branchId": 2,
  "allowedPrinterIds": [4], "allowedDepartmentIds": [3],
  "serverTimeUtc": "2026-12-25T19:58:05Z"
}
```

- Pairing codes are short-lived, single-use, stored hashed.
- A valid pairing code must succeed even if the PC previously held a
  **revoked** credential (re-pair after revoke/replacement). The revoked
  credential must not block re-pair, and the old device stays fenced.
- Pairing a replacement device revokes/fences the previous device for the
  same branch/printer scope. Revoke takes effect immediately: subsequent
  claim/ACK/heartbeat with the old credential returns **401**, and the
  agent preserves its local queue while prompting re-login/re-pair (with a
  dismissed-prompt cooldown; manual tray re-login always available).

## Lost local queue / new device

The agent fails closed on a corrupt queue and quarantines it. If AppData is
wiped or a PC is replaced, the agent has no local memory that paper exited.
Therefore the server is the fence:

- Paper-started attempts are never auto-reclaimed (above).
- Replacement-device pairing revokes/fences the old device.
- Claim must not include jobs already `Printed`, paper-started `Ambiguous`,
  or claimed by a fenced device until operator/admin resolution.
- Admin UI/API must list Ambiguous/dead-letter jobs by company/branch/
  department/printer with attempt history and audited reissue/cancel.

## Idempotency and copies

- Job creation is idempotent per order/printer/copy/reason/version.
- Manual reprint creates a new job/copy or a new attempt with explicit
  reason; it never resurrects a Printed attempt silently.
- Wake-up (`PrintJobWakeup`) is only a hint. Claim/reconcile is truth.
- Zero-page/empty reports are rejected by the agent before the marker:
  no cut bytes, no `Printed`.

## Required backend tests before cutover

1. Concurrent claim race: exactly one winner/attempt.
2. Stale lease/attempt 409 for Received, Printing, PaperStarted, Spooled,
   Printed, Failed, Returned, and lease renew; 409 mutates nothing.
3. PaperStarted ACK fences the attempt: no other device can claim/reissue
   it, and lease expiry after PaperStarted becomes Ambiguous.
4. Printed ACK repeated with same attempt is idempotent.
5. Failed with `paperStarted=true` does not retry/reclaim.
6. Failed backoff 5/15/30/60s, 5th failure returns `status:"DeadLetter"`.
7. Returned keeps same job id, reissues with new `printAttemptId` + audit.
8. Cross-company/branch/department/printer and revoked-device claims fail.
9. Replacement device fences old device; lost-queue agent cannot reclaim a
   paper-started job.
10. Pair with valid code succeeds after prior credential was revoked;
    old credential then gets 401 on claim/ACK/heartbeat.
11. `agentCode` missing/wrong on claim, ACK, renew, heartbeat is rejected.
12. Claim/ACK/renew/heartbeat responses carry `serverTimeUtc`; lease expiry
    is computed in server time (device clock ±2h cannot break fencing).
13. Priority claim order: priority, then department/printer, then oldest.
14. Heartbeat/pair response shapes match this contract exactly.
