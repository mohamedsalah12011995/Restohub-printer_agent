# Phase 2 live-test prerequisite checklist

Complete this file with the environment owner before starting the agent. Do not
put passwords, tokens, printing codes, or other secrets in this file. Record
only non-secret identifiers and a secure reference to where the secret is held.

**Stop gate:** if any item marked **required** is unchecked, do not run the live
test. Do not substitute production credentials, a production branch, or a
production printer.

## A. Environment ownership and scope

| ID | Required item | Verified value/reference | Owner | Status |
|---|---|---|---|---|
| A1 | Dedicated test backend URL, including trailing `/` |  |  | [ ] |
| A2 | Test branch/tenant ID and branch name |  |  | [ ] |
| A3 | Approval to create one test order in this branch |  |  | [ ] |
| A4 | Approved test window; no production traffic will be affected |  |  | [ ] |
| A5 | Named environment owner available during the test |  |  | [ ] |
| A6 | Cleanup owner and cleanup procedure for test order/queue/captures |  |  | [ ] |

## B. Agent account and SignalR registration

| ID | Required item | Verified value/reference | Owner | Status |
|---|---|---|---|---|
| B1 | Dedicated test agent account email (not a production account) |  |  | [ ] |
| B2 | Password available through the approved secret channel | held in:  |  | [ ] |
| B3 | Test branch printing code, matching the branch's `PrintingAgentCode` | held in:  |  | [ ] |
| B4 | Agent login succeeds with the test account and branch code |  |  | [ ] |
| B5 | Agent `Register` result is shown as `Agent Registered, AgentCode = ...` |  |  | [ ] |
| B6 | Backend can route `Print` to that registered agent code |  |  | [ ] |

> The login endpoint checks the account credentials but the hub registration
> uses the code entered in the login form. The backend routes to
> `Accessor.Get(branchId)`. A valid-looking but wrong printing code can
> authenticate yet receive no `Print` events. Verify B3 and B6 before creating
> an order.

## C. Test printer mapping

| ID | Required item | Verified value/reference | Owner | Status |
|---|---|---|---|---|
| C1 | Every printer row for the test branch has been inspected |  |  | [ ] |
| C2 | Exactly one default printer is configured for the baseline test |  |  | [ ] |
| C3 | Default printer `IPAddress` is `127.0.0.1` |  |  | [ ] |
| C4 | Default printer `Port` is `19100` |  |  | [ ] |
| C5 | The test branch has no printer row with a production IP/port |  |  | [ ] |
| C6 | Non-default printer rows are absent or also test-only and understood |  |  | [ ] |
| C7 | Agent host and mock printer are the same Windows host |  |  | [ ] |
| C8 | Port `19100` is free before the mock starts |  |  | [ ] |
| C9 | Mock printer can bind `127.0.0.1:19100` and write captures |  |  | [ ] |

Do not rely on `AppSettings.json` to select the printer. The agent uses
`PrintRecord.Printer.IPAddress` and `.Port` from the backend payload. The
preflight must prove that the **backend** will return the loopback printer.

## D. Test order and status verification

| ID | Required item | Verified value/reference | Owner | Status |
|---|---|---|---|---|
| D1 | Approved safe test-order creation path and one test order prepared |  |  | [ ] |
| D2 | Test order contains no real customer name, phone, address, or payment data |  |  | [ ] |
| D3 | Test order has at least one printable item and the test printer mapping |  |  | [ ] |
| D4 | WhatsApp test number/endpoint is safe, or the order has no phone |  |  | [ ] |
| D5 | Read-only access to verify `GetOrderRDLC`/`IsPrinted` after sync |  |  | [ ] |
| D6 | Read-only verifier can inspect the test order without changing it |  |  | [ ] |
| D7 | Test order ID will be recorded only in sanitized evidence |  |  | [ ] |

## E. Local test host and isolation

| ID | Required item | Verified value/reference | Owner | Status |
|---|---|---|---|---|
| E1 | Isolated test agent directory exists outside the production install |  |  | [ ] |
| E2 | Test queue directory is new/empty; existing queue data is preserved |  |  | [ ] |
| E3 | Capture directory is new/empty and writable |  |  | [ ] |
| E4 | Test `AppSettings.json` is copied from the test template, not production |  |  | [ ] |
| E5 | Production `AppSettings.json` and `AppAuth.json` are not copied |  |  | [ ] |
| E6 | Build/test baseline passes on the test host |  |  | [ ] |
| E7 | Log collection method is agreed (the agent log is in-memory) |  |  | [ ] |
| E8 | No existing repository changes or queue files will be deleted/reset |  |  | [ ] |

## F. Evidence and rollback

| ID | Required item | Verified value/reference | Owner | Status |
|---|---|---|---|---|
| F1 | Capture `.bin` and `.metadata.json` will be retained until review |  |  | [ ] |
| F2 | Queue state observations will be recorded |  |  | [ ] |
| F3 | Backend status read-back will be recorded |  |  | [ ] |
| F4 | Test branch printer mapping will be reverted after the test |  |  | [ ] |
| F5 | Test order/customer data cleanup is approved |  |  | [ ] |
| F6 | Test agent directory/queue/captures cleanup is approved |  |  | [ ] |
| F7 | `PhysicalPrintConfirmed=false` will be reported, not physical success |  |  | [ ] |

## Sign-off

- Environment owner: ______________________ Date: __________
- Test operator: ___________________________ Date: __________
- Approved branch: _________________________ Window: __________
- Secure secret references (no secret values): ______________________________
- Go / no-go: [ ] GO  [ ] NO-GO
