# Durable printing — required server contract

This is the contract the Printer Agent now sends/expects. Backend durable
printing was implemented locally but not pushed (GitHub 429 at the time);
these items must be verified/implemented in Backend before durable cutover.
Do not enable durable mode until every **must** below is tested on Test.

## Claim

- `POST api/PrintJobs/claim` returns jobs with `id`, `orderId`,
  `companyId`, `branchId`, `departmentId`, `printerId`, `copyNumber`,
  `reason`, `priority`, `status`, `attemptCount`, `leaseToken`,
  `leaseExpiresAtUtc`, `createdAtUtc`, `idempotencyKey`, and
  **`printAttemptId`**.
- Claim is atomic: two agents/devices cannot claim the same job/attempt.
- Every claim/reissue creates a **new `printAttemptId`**. Reclaim after a
  paper-started attempt must not silently reuse the old attempt.
- Server derives company/branch/department/printer scope from the verified
  staff/device identity. It must not trust scope IDs from the agent body.
- A paired device may claim only its allowed branch/printers/departments.
  Pairing a replacement device must fence/revoke the old device for that
  branch/printer scope, or explicitly allow multiple devices with atomic
  claim still preventing duplicates.

## ACK and lease

`POST api/PrintJobs/{id}/ack` body includes `leaseToken`, `stage`,
`printAttemptId`, `paperStarted`, `error`, `agentCode`, and device identity
when paired.

Stages: `Received`, `Printing`, `Spooled`, `Printed`, `Failed`, `Returned`.

- **Stale lease/attempt = HTTP 409 at every stage**, including `Printed`
  and lease renewal. A 409 must not mutate the job.
- **`Printed` is idempotent** for the same job + `printAttemptId`: repeating
  it after ACK loss returns success and does not create another copy/job.
- `Failed` means **no byte was written**. Server must reject or quarantine
  `Failed` with `paperStarted=true`; it must not schedule automatic retry.
- Once `Printing`/`Spooled` is accepted with `paperStarted=true`, lease
  expiry alone must not make the job claimable by another agent. It becomes
  server-visible `Ambiguous` (or equivalent) requiring operator resolution.
- `Returned` is an explicit operator decision that paper did not exit or
  that the job may be reissued. Only then may server requeue it, with a new
  `printAttemptId` and an audit record (operator, note, prior attempt).
- Operator mark-printed uses `Printed` with the saved lease/attempt and an
  audit note. If the lease is stale, server returns 409 and the job remains
  Ambiguous for admin resolution; it must not auto-reprint.
- `POST api/PrintJobs/{id}/lease/renew` with `leaseToken` +
  `printAttemptId` extends only the current attempt and returns the job with
  the new expiry (and lease token if rotated). Stale attempt = 409.

## Lost local queue / new device

The agent fails closed on a corrupt queue and quarantines it. If AppData is
wiped or a PC is replaced, the agent has no local memory that paper exited.
Therefore the server is the fence:

- Paper-started attempts are never auto-reclaimed (above).
- Replacement-device pairing revokes/fences the old device.
- Claim responses must not include jobs already `Printed`, `Ambiguous`
  paper-started, or claimed by a fenced device until operator/admin
  resolution.
- Admin UI/API must list Ambiguous/dead-letter jobs by company/branch/
  department/printer with attempt history and audited reissue/cancel.

## Idempotency and copies

- Job creation is idempotent per order/printer/copy/reason/version.
- Manual reprint creates a new job/copy or a new attempt with explicit
  reason; it never resurrects a Printed attempt silently.
- Wake-up (`PrintJobWakeup`) is only a hint. Claim/reconcile is truth.

## Required backend tests before cutover

1. Concurrent claim race: exactly one winner/attempt.
2. Stale lease 409 for Received, Printing, Spooled, Printed, Failed,
   Returned, and lease renew.
3. Printed ACK repeated with same attempt is idempotent.
4. Failed with `paperStarted=true` does not retry/reclaim.
5. Paper-started lease expiry becomes Ambiguous, not claimable.
6. Returned reissues with a different `printAttemptId` and audit.
7. Cross-company/branch/department/printer and revoked-device claims fail.
8. Replacement device fences old device; lost-queue agent cannot reclaim a
   paper-started job.
