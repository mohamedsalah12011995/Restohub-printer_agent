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
{ "maxJobs": 10, "agentCode": "…", "deviceId": "33333333-3333-3333-3333-333333333333", "deviceCredential": "…" }
```

Response `200`:

```json
{
  "jobs": [{
    "id": "11111111-1111-1111-1111-111111111111", "orderId": 456, "companyId": 1, "branchId": 2,
    "departmentId": 3, "printerId": 4, "copyNumber": 1,
    "reason": "OrderCreated", "priority": 10, "status": "Claimed",
    "attemptCount": 1, "printAttemptId": "22222222-2222-2222-2222-222222222222",
    "leaseToken": "opaque", "leaseExpiresAtUtc": "2026-12-25T20:00:00Z",
    "createdAtUtc": "2026-12-25T19:58:00Z",
    "idempotencyKey": "order:456:printer:4:copy:1:v1",
    "serverTimeUtc": "2026-12-25T19:58:05Z"
  }],
  "serverTimeUtc": "2026-12-25T19:58:05Z"
}
```

- Claim is atomic: two agents/devices cannot claim the same job/attempt.
- `id`, `deviceId`, and `printAttemptId` are **Guid strings**, never integers.
- In strict mode (`RequirePaperStartedAck=true`, default) every
  claim/reissue creates a **new, non-null `printAttemptId`**. It is
  **mandatory**: the agent rejects a claimed job with null/empty attempt
  before queueing/printing, logging `missing-print-attempt-id` with a
  rejected-claim counter/status signal, because attempt reset (N1) depends
  on it. The agent resets marker/ACK/bytes and all attempt-scoped progress
  when it changes. Compatibility mode below is the only exception.
- Priority order: higher `priority` first, then department/printer, then
  oldest `createdAtUtc`.
- Replacement-device pairing must fence/revoke the old device for that
  branch/printer scope, or explicitly allow multiple devices with atomic
  claim still preventing duplicates.

## Lease duration, renewal, attempts, dead-letter

- **Lease duration: 120 seconds** from claim/renew (server time).
- Agent renews during printing every
  `min(30s, max(5s, remainingLease/3))`, matching the shipped code.
  Renewal is `POST api/PrintJobs/{id}/lease/renew` with
  `{leaseToken, printAttemptId, agentCode, deviceId, deviceCredential}` and
  returns the full job object above with new `leaseExpiresAtUtc`,
  `serverTimeUtc`, and a **mandatory `leaseToken`**. Renew **may rotate**
  the lease token; if it does, the old token is invalid immediately and
  the agent stores/uses only the latest token for subsequent ACK/renew.
  ACK responses may likewise rotate by returning `leaseToken`.
  Renew/ACK **must not change `printAttemptId`**; the response attempt, if
  present, must equal the claimed attempt. The agent logs a contract
  violation and keeps the claimed attempt if a server changes it.
  In compatibility mode (`RequirePaperStartedAck=false`, null-attempt claim)
  the agent **omits `printAttemptId` entirely** from ACK and renew request
  bodies; it never sends `"printAttemptId": null` or the empty Guid
  (`00000000-0000-0000-0000-000000000000`, treated as absent in compat and
  rejected as missing in strict mode). The backend must accept
  the absent property for a compat/null-attempt claim (DTO property must be
  nullable/optional) and must reject an absent attempt for a strict claim
  that was issued a `printAttemptId`. In strict mode the agent always sends
  the Guid.
  Stale lease/attempt = **409**, no mutation.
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
  "printAttemptId": "22222222-2222-2222-2222-222222222222", "paperStarted": true,
  "error": null, "agentCode": "…",
  "deviceId": "33333333-3333-3333-3333-333333333333", "deviceCredential": "…"
}
```

Response `200`:

```json
{ "id": "11111111-1111-1111-1111-111111111111", "status": "Printing", "paperStarted": true,
  "leaseToken": "current-or-rotated-token",
  "serverTimeUtc": "2026-12-25T19:58:06Z" }
```

`status` is the **resulting job status after the stage**, not an echo of
the stage name. Required mapping: `Received→Received`,
`Printing→Printing`, `PaperStarted→Printing` with `paperStarted=true`,
`Spooled→Spooled`, `Printed→Printed`, `Failed→Failed|DeadLetter`,
`Returned→Returned`. The agent branches on `Failed` returning
`status:"DeadLetter"`. `status` is one of
`Claimed|Received|Printing|Spooled|Printed|Failed|Returned|Ambiguous|DeadLetter`.
An **unknown stage must be rejected** (400) with no mutation; it must
never be treated as accepted. This is the deployment trap for an old
backend that does not know `PaperStarted`. When a `Failed` ACK exhausts attempts the
server returns `{ "id": "11111111-1111-1111-1111-111111111111", "status": "DeadLetter", "serverTimeUtc": … }`.
The agent does not retry it. Local retention: `DeadLetter` 30 days;
`Failed`, `Superseded`, and `PrintedAcked` without pending WhatsApp 7 days;
unresolved `Ambiguous` is never pruned. Pruning a terminal local record
also deletes its local operator-resolution/audit note (including a Return
audit on a Superseded record), so the server must retain the authoritative
attempt/operator audit history.

Stages in order: `Received` → `Printing` (`paperStarted=false`) →
**`PaperStarted`** (`paperStarted=true`, sent from inside the agent's
paper-started marker after the local queue flush and **before the first
printer byte**) → `Spooled` → `Printed`. Terminal/operator stages:
`Failed`, `Returned`.

- With `RequirePaperStartedAck=true` (default), the agent writes **no byte**
  until the `PaperStarted` ACK is accepted. Local state separates
  `paperMarkerWritten` (before ACK), `paperStartedAckAccepted`, and
  `paperBytesWritten` (persisted just before first byte). Marker-only
  means zero bytes. `PaperStarted` 409 ⇒ no byte, job superseded locally.
  Other PaperStarted ACK failure ⇒ no byte, job held marker-only
  `Ambiguous` for audited no-paper retry/operator resolution.
- `RequirePaperStartedAck=false` is an explicit temporary compatibility
  mode for a backend without `PaperStarted` and possibly without
  `printAttemptId`: null-attempt claims are accepted only here, no
  `PaperStarted` stage is sent, the local marker still precedes bytes, but
  the server has no mid-print fencing signal, N1 attempt reset is
  unavailable, and the duplicate window is wider. Ambiguous null-attempt
  jobs never auto-reprint and cannot use retry-no-paper; the only exits are
  Return-to-server (local Superseded, then a fresh claim may print) or
  Mark-printed. Locally rejected claims are logged with reason and are
  never silently dropped; real rejections also increment the
  rejected-claim counter and surface in status/tray. The routine
  `ambiguous-same-attempt` re-offer is the deliberate exception: it is
  logged once per job with no counter and no tray signal (the Ambiguous
  job itself is surfaced every poll), so the counter/tray signal keeps
  meaning "not printing". Repeated `already-printed-locally` re-offers
  while WhatsApp is pending are likewise de-duplicated after first signal.
- **`PaperStarted` is idempotent** for the same job + `printAttemptId` +
  current lease: repeating it after ACK loss returns
  `200 {status:"Printing",paperStarted:true}` and creates no copy.
  A stale attempt/lease still returns 409.
- **Stale lease/attempt = HTTP 409 at every stage**, including `Printed`,
  `PaperStarted`, and lease renewal. A 409 must not mutate the job.
- **`Printed` is idempotent** for the same job + `printAttemptId`: repeating
  it after ACK loss returns `200 {status:"Printed"}` and creates no copy.
- `Failed` means **no byte was written**. Server must reject/quarantine
  `Failed` with `paperStarted=true`; it must not schedule automatic retry.
- Once `PaperStarted`/`Spooled` is accepted, lease expiry alone must not
  make the job claimable. It becomes `Ambiguous` requiring operator action.
- `Returned` is an explicit audited operator decision. Its
  `paperStarted` field means **paper bytes may have been written**
  (`paperBytesWritten`), not merely that the local marker exists:
  marker-only/zero-byte returns send `paperStarted=false` and may be
  reissued normally; `paperStarted=true` means the operator explicitly
  confirmed duplicate risk after checking the printer/paper, and the server
  must audit that fact rather than treating it as an ordinary safe return.
  Response:
  `200 { "id": "11111111-1111-1111-1111-111111111111", "status": "Returned", "serverTimeUtc": … }`. The job
  keeps the **same job `id`** when reissued; reissue assigns a new
  `printAttemptId`, new lease, and an audit record (operator, note, prior
  attempt). It must not create a duplicate job row for the same copy.
- Operator mark-printed uses `Printed` with saved lease/attempt + audit
  note. Stale lease ⇒ 409, job stays Ambiguous, never auto-reprints.
- Operator Return when `paperBytesWritten=true` requires a second explicit
  duplicate-risk confirmation in the agent UI; without it the agent refuses
  locally and sends no `Returned` ACK. With it, the audit note records
  `DUPLICATE-RISK CONFIRMED`.
- Operator **retry-no-paper** (Ambiguous with `paperBytesWritten=false`,
  including marker-only ACK failure) is an agent-local audited action:
  per-job in-flight gate, renew lease first (409 ⇒ stays Ambiguous),
  conditional Ambiguous-only transition, then reprints the **same attempt**
  once. It does not depend on `Returned`. It is refused once bytes may
  have been written, and refused for compatibility-mode null attempts.

## Heartbeat

`POST api/PrintJobs/heartbeat`

Request:

```json
{ "printerStatuses": { "4": "SocketAccepted" }, "agentCode": "…",
  "deviceId": "33333333-3333-3333-3333-333333333333", "deviceCredential": "…" }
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
  "deviceId": "33333333-3333-3333-3333-333333333333", "deviceCredential": "shown-once",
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

## WhatsApp idempotency

Durable WhatsApp is sent only after Printed ACK with a stable
`Idempotency-Key` header and `IdempotencyKey` form field:
`restohub-whatsapp:{jobId}:{printAttemptId|null-attempt}:recipient-{hash}`,
persisted locally before sending. The key scope is **per recipient**: the
hash is a truncated SHA-256 of the recipient number (no phone plaintext in
the key/queue), so the same job/attempt to a different recipient is a
different key and must not be deduplicated away. The backend/WhatsApp
endpoint **must deduplicate** this exact key and return the original result
on repeat. If it ignores the key, a crash after provider acceptance but
before local MarkSent can still duplicate.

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
14. Heartbeat/pair response shapes match this contract exactly, including
    Guid `id`/`deviceId`/`printAttemptId` and pair `serverTimeUtc`.
15. Unknown ACK stage returns 400, mutates nothing, and is never accepted;
    ACK `status` follows the resulting-status mapping above.
16. `PaperStarted` repeated with same attempt/lease is idempotent;
    stale attempt/lease is 409.
17. Renew token rotation: response carries new `leaseToken`, old token
    then fails ACK/renew, new token succeeds.
18. Claim never returns null/empty `printAttemptId`; agent rejection is
    covered by its harness.
19. WhatsApp endpoint deduplicates the recipient-scoped `Idempotency-Key`
    across repeat sends to the same recipient, but does not suppress the
    same job/attempt sent to a different recipient.
20. Renew/ACK responses never change `printAttemptId` for a claimed attempt.
21. Compat ACK/renew with `printAttemptId` **absent** (never JSON null)
    succeeds for a null-attempt claim; absent attempt on a strict claim is
    rejected. Returned `paperStarted=false` (marker-only) reissues normally;
    `paperStarted=true` is audited as duplicate-risk-confirmed.
