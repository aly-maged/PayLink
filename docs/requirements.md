# PayLink — Phase 1 Requirements Pack

**Project:** PayLink Year Work Project
**Phase:** 1 — Requirements
**Authoritative source:** *PayLink Year Work Project – Student Brief* (referred to below as "the brief"; section numbers refer to the brief)
**Technology (declared for Phase 1):** ASP.NET Core / .NET, PostgreSQL, Docker + Docker Compose, GitHub Actions, PlantUML/Mermaid

> **How to read this document.**
> - Anything labelled **Brief** is stated in the brief and must not be changed.
> - Anything labelled **Decision** (D-xx) is a **team decision** taken because the brief leaves something open. Decisions are *not* official requirements and are listed in Section 6 so the instructor can overrule them.
> - All numbers come from the brief and are configuration values (brief §2.6: "Put them in configuration, not in code").

---

## 1. Problem Summary

**What PayLink is.** PayLink is a company in Egypt (similar to Fawry or Vodafone Cash). Its backend lets customers pay utility bills — electricity, water, mobile top-up and internet — from a digital **wallet** in EGP, through a mobile app or through **agents** (small shops with a PayLink terminal).

**The business problem.** Customers do not want to queue at the electricity office, and **billers** (the utility companies) want to be paid fast and correctly. PayLink earns money from a small **service fee** on each payment and pays **commission** to agents. Because PayLink holds customers' money in wallets, a customer who is charged twice, or charged for a payment the biller never received, destroys trust, costs the company money and may attract regulators. Management wants a backend that is correct with money, easy to extend with new billers, and ready for the busiest day of the month.

**Who uses it.** Customers (basic or verified), agents, admins and support employees; PayLink integrates with four external billers (ElectroCo, AquaCo, TopUpNet, NetCo) and with SMS / email / push providers.

**A typical payment (brief §2.2).** Sara logs in and the system checks her verification level (basic accounts: at most 5,000 EGP per day). She enters her meter number; PayLink asks ElectroCo, which reports 350.00 EGP due. PayLink adds its 2.50 EGP fee and shows a total of 352.50 EGP. Fraud checks run (daily limit, payments in the last minute, blocked account). 352.50 EGP is moved from her available balance to a held balance. PayLink sends the payment to ElectroCo with a unique reference. When ElectroCo answers "paid", the hold becomes a final charge, PayLink credits its fee income and records agent commission if an agent was involved. Sara receives an SMS and a push notification. At night ElectroCo's settlement file is compared with PayLink's records and every difference is reported.

**Why correctness, money safety, idempotency and biller reliability matter.**
- *Correctness / money safety:* the wallet balance is the sum of ledger entries and must never go negative; money uses exact decimal types, never floating point.
- *Idempotency:* mobile networks are slow and clients resend; the same payment sent twice must produce one charge and return the first result.
- *Biller reliability:* "every step can fail". Billers differ (fast JSON, slow SOAP-style XML, asynchronous callbacks, daily batch CSV), time out, refuse or call back twice. The system must neither lose money nor refund money that the biller may have received — a payment in **Unknown** is never refunded automatically.

---

## 2. Stakeholders

Only stakeholders supported by the brief are listed.

| Stakeholder | Role | Main needs / interests | Interactions with PayLink |
|---|---|---|---|
| **Customer** (e.g. Sara) — basic or verified | Pays bills from a wallet via the mobile app | Fast, correct payments; never charged twice or for an unreceived payment; see balance (available/held) and history; clear failure reasons; receipts | Registers, tops up, lists billers, runs bill inquiry, pays, receives SMS/push, may request a refund |
| **Agent** | Small shop with a PayLink terminal; pays on behalf of customers | Earn commission (40% of the service fee); accept cash top-ups; reliable terminal | Pays/tops up for customers; commission credited to the agent's wallet on completion |
| **Admin** | PayLink operations/configuration | Manage billers/services; change fees and limits without redeploying; accountability; business totals | Adds/edits/disables billers and services; edits fee and limit values; views daily totals; actions are audited |
| **Support employee** | Customer-support staff | Find any payment by reference with full history; block/unblock accounts; resolve reconciliation differences; approve refunds | Searches payments, blocks/unblocks accounts, reviews reconciliation reports, approves refunds |
| **Billers** — ElectroCo, AquaCo, TopUpNet, NetCo (external systems) | Companies issuing bills and receiving payments | Get paid fast and correctly; unique payment references; no duplicate payments | Inquiry and payment calls (REST/JSON, SOAP-style XML, async callbacks, daily batch CSV); settlement files |
| **PayLink management / company** | Business owner | Fee income; trust; correct handling of customers' money; extensibility (new billers); readiness for the busiest day | Sets business rules (fees, limits, promotions); consumes totals and reports |
| **Regulators** (indirect) | External authority | Customers' money safely held; no double charges; traceability | No direct interaction in the brief; mentioned as a risk (§2.1). Drives audit and correctness requirements |
| **Notification providers** (SMS, email, push) (external systems) | Deliver messages | Valid requests; failures handled by retry | Called by Notifications; may be down (hard case 5) |
| **Instructors / TAs** (project stakeholders) | Course staff | Complete, testable, prioritised requirements; ambiguities resolved | Grade Phase 1 and Phase 2; clarify ambiguities |

---

## 3. Functional Requirements → User Stories

Conventions:
- Story **US-nn** derives from **FR-nn** (same number).
- Priorities are exactly those in the brief.
- Money values are in EGP; "configured value" means taken from configuration (§2.6 of the brief).
- Decisions referenced as **(D-xx)** are defined in Section 6.

### Reference: business rules from the brief (§2.6) — unchanged

| Rule | Value |
|---|---|
| Daily payment limit | 5,000 EGP basic / 30,000 EGP verified |
| Min / max single payment | 5 EGP / 10,000 EGP |
| Fee: electricity and water | Fixed 2.50 EGP |
| Fee: mobile top-up | 1.5% of the amount, minimum 1 EGP |
| Fee: internet | 2 EGP up to 200 EGP, 4 EGP above |
| Promotion | Fee 0 for one chosen biller between configurable start and end dates |
| Agent commission | 40% of the service fee, credited to the agent's wallet when the payment completes |
| Velocity rule | More than 5 payments in 60 seconds from one account → blocked for 10 minutes |
| Biller timeout | 10 seconds for live billers; then payment becomes Unknown |
| Retries | Unknown payment re-queried up to 3 times (after 1, 5 and 15 minutes), then waits for reconciliation |
| Notification retry | Failed SMS/email retried 3 times, then marked undelivered |
| Rounding | Exact decimal types, never floating point |

### Payment life cycle (brief §2.5) — the only allowed transitions

| From | Event | To |
|---|---|---|
| Initiated | Fraud checks pass and wallet has enough funds | FundsHeld |
| Initiated | Fraud check fails or funds insufficient | Rejected |
| FundsHeld | Request sent to biller | SentToBiller |
| SentToBiller | Biller confirms | Completed |
| SentToBiller | Biller refuses | Failed |
| SentToBiller | No answer within the timeout | Unknown |
| Unknown | Biller later confirms (callback, retry or settlement file) | Completed |
| Unknown | Biller later refuses, or reconciliation finds no payment | Failed |
| Failed | Hold released to the wallet | Refunded |

Final states: Completed, Rejected, Refunded. An Unknown payment is never refunded automatically.

---

#### US-01 — Customer registration with basic level

**Source:** FR-1
**Priority:** Must

**User Story:**

> As a new customer, I want to register an account, so that I get a wallet and can start paying bills.

**Acceptance Criteria:**

**Scenario 1 — Successful registration**
- Given a person who is not yet registered
- When they submit valid registration details
- Then a customer account is created with verification level **basic**
- And a wallet in EGP is created with available balance 0.00 and held balance 0.00

**Scenario 2 — Basic limits apply immediately**
- Given a newly registered customer
- When they attempt payments after registration
- Then the basic daily limit of 5,000 EGP applies to them

**Scenario 3 — Invalid or duplicate registration**
- Given a registration request with missing/invalid details, or details of an already registered customer (D-05 defines the unique identifier)
- When the request is submitted
- Then no account is created and a clear error reason is returned

---

#### US-02 — Upgrade customer to verified

**Source:** FR-2
**Priority:** Should

**User Story:**

> As a customer, I want my account upgraded to verified, so that I can pay up to the higher daily limit.

**Acceptance Criteria:**

**Scenario 1 — Upgrade raises the limit**
- Given a basic customer
- When an authorised support employee or admin upgrades the customer to verified (D-04)
- Then the customer's verification level becomes **verified**
- And their daily payment limit becomes **30,000 EGP** instead of **5,000 EGP**

**Scenario 2 — Upgrade is audited**
- Given a customer is upgraded
- When the upgrade completes
- Then an audit record exists with who performed it, when, and why

**Scenario 3 — Already verified**
- Given a customer who is already verified
- When an upgrade is requested again
- Then the level stays verified and no duplicate change is applied

---

#### US-03 — View wallet balances and history

**Source:** FR-3
**Priority:** Must

**User Story:**

> As a customer, I want to see my available balance, held balance and transaction history, so that I always know how much money I can spend and what happened to it.

**Acceptance Criteria:**

**Scenario 1 — Balances shown**
- Given Sara has 1,000.00 EGP available and a payment of 352.50 EGP is in FundsHeld
- When she views her wallet
- Then she sees the available balance and the held balance as separate values, each computed from ledger entries

**Scenario 2 — History**
- Given a customer with top-ups, holds, completed payments and refunds
- When they view their transaction history
- Then each money movement appears with date, type, amount and related payment reference (if any)

**Scenario 3 — Own data only**
- Given two customers
- When customer A requests their wallet
- Then customer B's balance and history are never returned

---

#### US-04 — Top up the wallet

**Source:** FR-4
**Priority:** Must

**User Story:**

> As a customer, I want to top up my wallet by simulated card or agent cash, so that I have funds to pay bills.

**Acceptance Criteria:**

**Scenario 1 — Simulated card top-up**
- Given a customer with a wallet balance of 0.00 EGP
- When they top up 500.00 EGP by simulated card
- Then their available balance becomes 500.00 EGP via a ledger entry

**Scenario 2 — Agent cash top-up**
- Given a customer paying 200.00 EGP cash to an agent
- When the agent records the top-up for that customer
- Then the customer's available balance increases by 200.00 EGP and the agent is recorded in the entry

**Scenario 3 — Invalid amount**
- Given a top-up request with zero, negative or non-decimal-valid amount
- When submitted
- Then it is rejected with a clear reason and no ledger entry is created

---

#### US-05 — Ledger-based balances

**Source:** FR-5
**Priority:** Must

**User Story:**

> As PayLink's finance owner, I want every balance change recorded as a ledger entry and balances computed from the ledger, so that money is traceable and balances can never be silently overwritten.

**Acceptance Criteria:**

**Scenario 1 — Entry per change**
- Given any operation that changes a balance (top-up, hold, hold release, final charge, fee income, commission, refund)
- When the operation completes
- Then at least one ledger entry exists for it

**Scenario 2 — Balance equals ledger sum**
- Given a wallet with any history
- When its balance is requested
- Then available and held balances equal the sums of their respective ledger entries

**Scenario 3 — No direct balance overwrite**
- Given a wallet with an existing balance
- When a balance-changing operation is performed
- Then the resulting balance is supported by corresponding ledger entries
- And corrections to a balance are made through new ledger entries rather than silently overwriting the existing balance

**Scenario 4 — Exact decimals**
- Given amounts such as 352.50 and 0.10 + 0.20
- When balances are computed
- Then results are exact (e.g. 0.30) with no floating-point error

---

#### US-06 — Manage billers and services

**Source:** FR-6
**Priority:** Must

**User Story:**

> As an admin, I want to add, edit and disable billers and services, so that PayLink can change its catalog without code changes.

**Acceptance Criteria:**

**Scenario 1 — Add**
- Given an admin
- When they add a biller with a service, required input fields and min/max amounts
- Then the biller and service are stored and become active

**Scenario 2 — Edit**
- Given an existing service
- When the admin edits its name, input fields or min/max amounts
- Then subsequent customer requests use the new values

**Scenario 3 — Disable**
- Given an active biller
- When the admin disables it
- Then it no longer appears as payable and new payments to it are refused with a clear reason; existing in-flight payments are not altered

**Scenario 4 — Audited, admin-only**
- Given any add/edit/disable action
- When it succeeds
- Then an audit record (who, when, why) exists; a non-admin is refused

---

#### US-07 — Browse billers and required fields

**Source:** FR-7
**Priority:** Must

**User Story:**

> As a customer, I want to see the list of billers and the input fields each requires, so that I know what to enter (e.g. meter number or phone number).

**Acceptance Criteria:**

**Scenario 1 — List**
- Given active billers ElectroCo, AquaCo and TopUpNet
- When a customer requests the biller list
- Then each active biller and its services are returned

**Scenario 2 — Required fields**
- Given the customer selects ElectroCo electricity
- When they view the service
- Then the required field "meter number" is shown; for TopUpNet the required field is "phone number"

**Scenario 3 — Disabled hidden**
- Given a disabled biller
- When the list is requested
- Then it is not offered for payment

---

#### US-08 — Bill inquiry with fee and total

**Source:** FR-8
**Priority:** Must

**User Story:**

> As a customer, I want to run a bill inquiry and see the amount, fee and total before paying, so that I know exactly what I will be charged.

**Acceptance Criteria:**

**Scenario 1 — Electricity example**
- Given a valid ElectroCo meter number whose bill is 350.00 EGP
- When the customer runs an inquiry
- Then PayLink shows amount 350.00 EGP, fee 2.50 EGP and total 352.50 EGP

**Scenario 2 — Biller unreachable or error**
- Given the biller errors or is unreachable during inquiry
- When the inquiry is run
- Then the customer gets a clear error and no hold, ledger entry or charge is created

**Scenario 3 — Missing/invalid input**
- Given a required field is missing or invalid
- When the inquiry is run
- Then it is refused with a clear reason and the biller is not called

**Scenario 4 — No live inquiry biller**
- Given a biller without live inquiry (NetCo) or without a bill (mobile top-up, D-16)
- When the customer enters the amount to pay
- Then PayLink shows amount, fee and total computed from the entered amount

---

#### US-09 — Pay a bill from the wallet

**Source:** FR-9
**Priority:** Must

**User Story:**

> As a customer, I want to pay a bill from my wallet, so that I do not have to queue at the biller's office.

**Acceptance Criteria:**

**Scenario 1 — Happy path**
- Given Sara has at least **352.50 EGP** available and ElectroCo confirms a **350.00 EGP** bill
- When she pays
- Then the payment goes **Initiated → FundsHeld → SentToBiller → Completed**
- And **350.00 EGP** is recorded as the bill payment
- And **2.50 EGP** is recorded as PayLink service fee income
- And **352.50 EGP** is deducted from Sara's wallet

**Scenario 2 — Insufficient funds**
- Given a wallet with less available balance than the total
- When the customer pays
- Then the payment becomes Rejected with reason "insufficient funds", the biller is not called, and the balance is unchanged

**Scenario 3 — Unique reference**
- Given any accepted payment
- When it is sent to the biller
- Then it carries a unique payment reference

**Scenario 4 — Receipt**
- Given a payment completes
- When processing ends
- Then the customer receives notifications (see US-22)

---

#### US-10 — Idempotent payment requests

**Source:** FR-10
**Priority:** Must

**User Story:**

> As a customer on a slow network, I want a repeated request with the same idempotency key to return the original result, so that I am never charged twice.

**Acceptance Criteria:**

**Scenario 1 — Duplicate after completion** (hard case 1)
- Given a payment was created with idempotency key K and completed
- When the app sends the same request again with key K
- Then no new payment or ledger entry is created, and the original result is returned

**Scenario 2 — Duplicate while processing**
- Given a payment with key K is still in progress
- When a second request with key K arrives (even simultaneously)
- Then only one payment exists and the second request returns the first payment's current result

**Scenario 3 — Same key, different content**
- Given key K was used for a payment of 350.00 EGP
- When key K is sent with a different amount or biller
- Then the request is refused with a conflict error and nothing is charged (D-07)

**Scenario 4 — Missing key**
- Given a payment request without an idempotency key
- When submitted
- Then it is refused with a clear reason (D-07)

---

#### US-11 — Enforced payment life cycle

**Source:** FR-11
**Priority:** Must

**User Story:**

> As PayLink's engineering team, I want payments to follow the life cycle in section 2.5 and no other transitions, so that every payment is in exactly one valid state at all times.

**Acceptance Criteria:**

**Scenario 1 — Each allowed transition works**
- Given a payment in a given state
- When the corresponding event in the §2.5 table occurs
- Then it moves to exactly the state listed in the table

**Scenario 2 — Illegal transitions refused**
- Given a payment in Completed, Rejected or Refunded (final), or any transition not in the table (e.g. Failed → Completed, FundsHeld → Completed)
- When such a transition is attempted
- Then it is refused, the state is unchanged, and the attempt is logged

**Scenario 3 — Unknown never auto-refunded**
- Given a payment in Unknown
- When the system processes it
- Then it cannot move to Refunded directly; it may only move to Completed or Failed

**Scenario 4 — History**
- Given a payment
- When its history is read
- Then every state change is recorded with timestamp and cause

---

#### US-12 — Hold funds before calling the biller

**Source:** FR-12
**Priority:** Must

**User Story:**

> As a customer, I want my money held before the biller is called and released if the payment fails, so that I cannot be charged for an unreceived payment and cannot overspend.

**Acceptance Criteria:**

**Scenario 1 — Hold first**
- Given Sara has 1,000.00 EGP available and a total of 352.50 EGP
- When the payment passes fraud checks
- Then 352.50 EGP moves from available to held (available 647.50, held 352.50) *before* the biller request is sent

**Scenario 2 — Release on failure** (hard case 3)
- Given AquaCo refuses the payment with an error code
- When the payment becomes Failed
- Then the hold is released to the wallet, the payment becomes Refunded, and the customer receives an SMS with a clear reason

**Scenario 3 — Concurrency** (hard case 4)
- Given a wallet whose balance covers only one of two simultaneous payments
- When both arrive at the same moment
- Then exactly one is held and proceeds, the other is Rejected, and the balance never goes negative

**Scenario 4 — Hold kept while Unknown**
- Given a payment in Unknown
- When time passes
- Then the money stays held until the payment is resolved

---

#### US-13 — Timeouts become Unknown and are re-queried

**Source:** FR-13
**Priority:** Must

**User Story:**

> As a customer, I want a payment that times out to be treated as "being processed" and checked again, so that I am not wrongly charged or wrongly refunded.

**Acceptance Criteria:**

**Scenario 1 — Timeout** (hard case 2)
- Given ElectroCo takes 12 seconds to answer and the biller timeout is 10 seconds
- When 10 seconds pass without an answer
- Then the payment becomes Unknown, the customer is told it is being processed, and the money stays held

**Scenario 2 — Retry schedule**
- Given a payment has entered **Unknown** at time T
- When the retry rules run
- Then the payment is re-queried after **1 minute, 5 minutes, and 15 minutes from entering Unknown**
- And no more than **3 automatic re-queries** are performed (D-10)

**Scenario 3 — Retry resolves it**
- Given an Unknown payment and a re-query where the biller confirms
- When the confirmation arrives
- Then the payment becomes Completed (fee income and commission handled as in US-09/US-17); if the biller refuses, it becomes Failed and the hold is released (→ Refunded)

**Scenario 4 — Retries exhausted**
- Given 3 re-queries without a definitive answer
- When the 15-minute retry has finished
- Then the payment stays Unknown, funds remain held, and it waits for reconciliation (US-26); it is not refunded automatically

---

#### US-14 — TopUpNet asynchronous callbacks

**Source:** FR-14
**Priority:** Must

**User Story:**

> As PayLink's engineering team, I want to accept asynchronous TopUpNet callbacks and ignore duplicates, so that a mobile top-up completes exactly once.

**Acceptance Criteria:**

**Scenario 1 — Accepted, then success**
- Given a top-up payment is sent to TopUpNet and TopUpNet replies "accepted"
- When TopUpNet later calls the callback URL with "success"
- Then the payment remains in SentToBiller while waiting for the callback and then becomes Completed

**Scenario 2 — Duplicate callback** (hard case 6)
- Given a payment already Completed via a "success" callback
- When TopUpNet sends "success" again
- Then the payment is not completed twice, no new ledger entry is created, the callback is acknowledged, and the duplicate is logged

**Scenario 3 — Failed callback**
- Given a top-up awaiting the callback
- When TopUpNet calls back with "failed"
- Then the payment becomes Failed and the hold is released

**Scenario 4 — Unknown reference**
- Given a callback with a reference that matches no payment
- When received
- Then it is rejected/ignored and logged without changing any payment

**Scenario 5 — Conflicting late callback**
- Given a payment already Failed or Refunded
- When a "success" callback arrives
- Then no state transition happens (not allowed by §2.5), the event is logged and flagged for support (D-24)

---

#### US-15 — Support at least three billers with different formats

**Source:** FR-15
**Priority:** Must

**User Story:**

> As PayLink management, I want ElectroCo, AquaCo and TopUpNet supported through their own formats, so that customers can pay electricity, water and mobile bills and new billers can be added later.

**Acceptance Criteria:**

**Scenario 1 — ElectroCo**
- Given a meter-number inquiry/payment
- When PayLink calls ElectroCo (REST/JSON)
- Then inquiry by meter number and immediate confirmation are handled

**Scenario 2 — AquaCo**
- Given an AquaCo bill (SOAP-style XML, 2–4 seconds response)
- When PayLink pays it
- Then its field names and error codes are translated to PayLink's own model, and a payment above the bill amount is refused by the biller and handled as Failed

**Scenario 3 — TopUpNet**
- Given a mobile top-up
- When PayLink calls TopUpNet (REST/JSON, asynchronous)
- Then the "accepted" reply and later callback are handled (US-14)

**Scenario 4 — Resilience between billers**
- Given one biller is down
- When customers pay through other billers
- Then those payments are unaffected

**Scenario 5 — Extensibility** (hard case 8)
- Given a new biller must be added
- When it is integrated
- Then only a new integration and configuration are added and existing modules are unchanged

**Note:** NetCo (daily batch CSV) is optional per the brief and is not required for Phase 1/2 acceptance (see D-25).

---

#### US-16 — Fee calculation rules

**Source:** FR-16
**Priority:** Must

**User Story:**

> As PayLink management, I want fees calculated by the §2.6 rules including promotions, so that PayLink earns the right fee and customers see the right total.

**Acceptance Criteria:**

**Scenario 1 — Fixed fee (electricity, water)**
- Given a 350.00 EGP electricity bill (or any water bill)
- When the fee is calculated
- Then the fee is 2.50 EGP

**Scenario 2 — Mobile top-up percentage**

- Given a mobile top-up of 100.00 EGP
- When the fee is calculated
- Then the fee is 1.50 EGP (1.5% of the amount)

- Given a mobile top-up of 10.00 EGP
- When the fee is calculated
- Then the fee is 1.00 EGP because 1.5% equals 0.15 EGP and the minimum fee is 1.00 EGP

**Scenario 3 — Internet tiers**
- Given an internet payment of 200.00 EGP
- When the fee is calculated
- Then the fee is 2.00 EGP (up to 200 EGP); for 200.01 EGP the fee is 4.00 EGP (above 200 EGP) (D-14)

**Scenario 4 — Promotion**
- Given a promotion for one chosen biller with start and end dates
- When a payment to that biller is made within the promotion period
- Then the fee is 0.00 EGP; outside the period, or for a different biller, the normal fee applies

**Scenario 5 — Exact decimals**
- Given any fee calculation
- When computed
- Then exact decimal arithmetic is used with a defined rounding rule (D-13)

---

#### US-17 — Agent pays on behalf of customer and earns commission

**Source:** FR-17
**Priority:** Should

**User Story:**

> As an agent, I want to pay a bill on behalf of a customer and earn commission, so that my shop is rewarded for serving customers.

**Acceptance Criteria:**

**Scenario 1 — Commission on completion**
- Given an agent pays an electricity bill with a **2.50 EGP** service fee on behalf of a customer
- When the payment becomes **Completed**
- Then **1.00 EGP** (40% of 2.50 EGP) is credited to the agent's wallet through a ledger entry
- And the commission is credited **only once** for that payment

**Scenario 2 — No commission before completion or on failure**
- Given the payment is Rejected, Failed, Unknown or still in progress
- When the state is not Completed
- Then no commission is credited

**Scenario 3 — Commission once**
- Given a TopUpNet duplicate callback or a retried confirmation
- When a payment is confirmed more than once
- Then commission is credited only once

**Scenario 4 — No agent, no commission**
- Given a payment made directly by a customer
- When it completes
- Then no commission entry is created

**Scenario 5 — Promotion fee 0**
- Given the fee is 0.00 EGP during a promotion
- When an agent payment completes
- Then the commission is 0.00 EGP (40% of the fee)

---

#### US-18 — Reject payments above limits

**Source:** FR-18
**Priority:** Must

**User Story:**

> As a customer, I want to be told clearly when a payment exceeds the single-payment or daily limit, so that I understand why it was rejected.

**Acceptance Criteria:**

**Scenario 1 — Above single maximum**
- Given a payment of 10,000.01 EGP
- When submitted
- Then it is Rejected with reason "above maximum single payment of 10,000 EGP" and the biller is not called

**Scenario 2 — Below single minimum**
- Given a payment of 4.99 EGP
- When submitted
- Then it is Rejected with reason "below minimum single payment of 5 EGP"; exactly 5.00 and 10,000.00 EGP are accepted (D-03)

**Scenario 3 — Daily limit, basic**
- Given a basic customer who has already paid 4,900 EGP today
- When they submit a 200 EGP payment (total above 5,000 EGP)
- Then it is Rejected with reason "daily limit of 5,000 EGP exceeded" and no money is held (D-02)

**Scenario 4 — Daily limit, verified**
- Given a verified customer
- When their daily total would exceed 30,000 EGP
- Then the payment is Rejected with reason "daily limit of 30,000 EGP exceeded"

---

#### US-19 — Velocity rule

**Source:** FR-19
**Priority:** Should

**User Story:**

> As PayLink management, I want accounts blocked for 10 minutes after more than 5 payments in 60 seconds, so that rapid-fire fraud is stopped.

**Acceptance Criteria:**

**Scenario 1 — Sixth payment triggers block**
- Given an account has made 5 payments within 60 seconds
- When it submits a 6th payment within the same 60 seconds
- Then the payment is Rejected, the account is blocked for 10 minutes, and the reason is clear

**Scenario 2 — Exactly 5 allowed**
- Given an account makes exactly 5 payments within 60 seconds
- When they are processed
- Then none is blocked by the velocity rule

**Scenario 3 — Block lasts 10 minutes**
- Given an account blocked by the velocity rule
- When it tries to pay during the 10 minutes
- Then each attempt is Rejected with the reason "account blocked"; after 10 minutes payments are accepted again

**Scenario 4 — Other accounts unaffected**
- Given one account is velocity-blocked
- When other accounts pay
- Then they are not affected

---

#### US-20 — Support searches a payment

**Source:** FR-20
**Priority:** Must

**User Story:**

> As a support employee, I want to search a payment by reference and see its full history, so that I can answer customer questions and investigate problems.

**Acceptance Criteria:**

**Scenario 1 — Found**
- Given a payment reference
- When support searches it
- Then the payment is shown with customer, biller, amount, fee, total, current state and every state transition with timestamps

**Scenario 2 — Related events**
- Given a payment with biller calls, retries, callbacks and notifications
- When support views its history
- Then those events (including ignored duplicate callbacks) are visible

**Scenario 3 — Not found**
- Given an unknown reference
- When searched
- Then a "not found" result is returned without error

**Scenario 4 — Role restricted**
- Given a customer or agent
- When they try the support search
- Then access is refused

---

#### US-21 — Support blocks and unblocks accounts

**Source:** FR-21
**Priority:** Should

**User Story:**

> As a support employee, I want to block and unblock an account, so that I can stop suspected misuse and restore legitimate customers.

**Acceptance Criteria:**

**Scenario 1 — Block**
- Given an active account
- When support blocks it with a reason
- Then new payments from it are Rejected with reason "account blocked" (blocked-account fraud check)

**Scenario 2 — Unblock**
- Given a blocked account
- When support unblocks it
- Then new payments are accepted again (subject to other rules)

**Scenario 3 — In-flight payments unaffected**
- Given a payment already in FundsHeld, SentToBiller or Unknown
- When the account is blocked
- Then that payment continues its life cycle (D-26)

**Scenario 4 — Audited**
- Given a block or unblock
- When performed
- Then an audit record (who, when, why) is written

---

#### US-22 — SMS and push on completion and failure

**Source:** FR-22
**Priority:** Must

**User Story:**

> As a customer, I want an SMS and a push message when my payment completes or fails, so that I always have a receipt or know what went wrong.

**Acceptance Criteria:**

**Scenario 1 — Completion**
- Given a payment becomes Completed
- When processing ends
- Then the customer receives one SMS and one push message with the reference and amount

**Scenario 2 — Failure**
- Given a payment becomes Failed (e.g. AquaCo error)
- When processing ends
- Then the customer receives an SMS and a push message with a clear reason

**Scenario 3 — Provider down** (hard case 5)
- Given the SMS provider is down when a payment completes
- When the notification fails
- Then the payment still completes and is not rolled back

**Scenario 4 — No duplicates**
- Given a duplicate callback or retry confirmation
- When the payment is already Completed
- Then no second completion message is sent

---

#### US-23 — Notification retry and undelivered status

**Source:** FR-23
**Priority:** Should

**User Story:**

> As a support employee, I want failed notifications retried 3 times and then marked undelivered, so that temporary outages are tolerated and permanent failures are visible.

**Acceptance Criteria:**

**Scenario 1 — Retry then success**
- Given an SMS fails on the first attempt
- When a retry succeeds
- Then the notification is marked delivered and no further retries occur

**Scenario 2 — Exhausted** (hard case 5)
- Given the SMS provider stays down
- When the SMS has been retried **3 times after the initial attempt** and still fails
- Then it is marked **undelivered**
- And the payment status is unchanged
- And no further SMS retries are attempted (D-18)

**Scenario 3 — Email**
- Given an email notification fails
- When it is processed
- Then the same retry rule applies: **3 retries after the initial attempt**, then the notification is marked **undelivered**
- And the payment status is unchanged (D-18)

**Scenario 4 — Visible**
- Given an undelivered notification
- When support views the payment history
- Then the undelivered status is visible

---

#### US-24 — Edit fee and limit values without redeploying

**Source:** FR-24
**Priority:** Should

**User Story:**

> As an admin, I want to edit fee and limit values without redeploying, so that business rules can change quickly and safely.

**Acceptance Criteria:**

**Scenario 1 — Edit fee**
- Given the electricity/water fee is 2.50 EGP
- When an admin changes it through the admin interface
- Then new payments use the new fee without restarting or redeploying

**Scenario 2 — Edit limits**
- Given the basic daily limit is 5,000 EGP
- When an admin changes it
- Then subsequent limit checks use the new value

**Scenario 3 — Promotion dates**
- Given a promotion with start and end dates
- When an admin edits them
- Then fee calculation uses the new dates

**Scenario 4 — Validation and audit**
- Given an invalid value (negative, non-numeric)
- When submitted
- Then it is refused; every successful change is audited with old value, new value, who, when and why (D-19)

---

#### US-25 — Audit log of money movements and admin actions

**Source:** FR-25
**Priority:** Must

**User Story:**

> As a regulator-facing PayLink owner, I want every money movement and admin action written to an audit log, so that I can always show who did what, when and why.

**Acceptance Criteria:**

**Scenario 1 — Money movement**
- Given any ledger entry (top-up, hold, release, charge, fee, commission, refund)
- When it is created
- Then **at least one corresponding audit record** exists
- And the audit record contains **who, when and why**
- And every ledger entry has audit coverage (100%)

**Scenario 2 — Admin action**
- Given an admin adds/edits/disables a biller or service, or edits a fee/limit
- When the action succeeds
- Then an audit record exists

**Scenario 3 — System actors**
- Given a system-initiated movement (callback, retry, reconciliation)
- When it happens
- Then the audit record names the system component as "who" and the cause as "why" (D-21)

**Scenario 4 — Immutable**
- Given an audit record
- When any user or code attempts to modify or delete it
- Then the system provides no way to do so

---

#### US-26 — Daily reconciliation report

**Source:** FR-26
**Priority:** Should
**Module:** Reconciliation (extra)

**User Story:**

> As a support employee, I want a daily reconciliation report from the biller's settlement file, so that differences between PayLink's records and the biller's are found and reviewed.

**Acceptance Criteria:**

**Scenario 1 — Matching**
- Given a settlement file whose payments all match PayLink's records
- When reconciliation runs
- Then the report shows all payments matched and no differences

**Scenario 2 — Failed but settled** (hard case 7)
- Given the settlement file lists a payment that PayLink has as Failed
- When reconciliation runs
- Then the difference is flagged in the report for support to review (no automatic money movement)

**Scenario 3 — Unknown resolved**
- Given an **Unknown** payment whose reference appears in the settlement file
- When reconciliation confirms that the biller received the payment
- Then the payment becomes **Completed**
- And when reconciliation confirms that the biller did not receive the payment
- Then the payment becomes **Failed**
- And the held funds are released through the normal failure/refund process (D-11)

**Scenario 4 — Other differences**
- Given the file contains a payment PayLink does not have, or an amount mismatch, or PayLink has a Completed payment missing from the file
- When reconciliation runs
- Then each is listed as a difference with its type (D-12)

---

#### US-27 — Customer requests a refund; support approves

**Source:** FR-27
**Priority:** Could

**User Story:**

> As a customer, I want to request a refund of a completed payment that support can approve, so that mistakes can be corrected.

**Acceptance Criteria:**

**Scenario 1 — Request**
- Given a Completed payment
- When the customer requests a refund with a reason
- Then a refund request is recorded as pending and visible to support

**Scenario 2 — Approval**
- Given a pending refund request
- When support approves it
- Then the money is returned to the customer's wallet through ledger entries and an audit record is written (D-01)

**Scenario 3 — Rejection**
- Given a pending refund request
- When support declines it
- Then no money moves and the customer is informed

**Scenario 4 — Not eligible**
- Given a payment that is not Completed (e.g. Unknown, Failed)
- When a customer requests a refund
- Then it is refused with a clear reason (Failed payments are refunded automatically through the life cycle; Unknown payments are never refunded automatically)

**Scenario 5 — Only once**
- Given a **Completed** payment with an already approved refund request
- When another refund is requested for the same payment
- Then the new refund request is **refused**
- And no additional refund ledger entries are created
- And no additional money is returned to the customer

---

#### US-28 — Admin daily totals

**Source:** FR-28
**Priority:** Could

**User Story:**

> As an admin, I want to view daily totals of payments, fees earned, commissions paid and failures per biller, so that I can monitor the business.

**Acceptance Criteria:**

**Scenario 1 — Totals**
- Given a day with Completed payments, fees and agent commissions
- When the admin requests that day's totals
- Then the system shows the total payments, fees earned and commissions paid for that day

**Scenario 2 — Failures per biller**
- Given Failed payments for ElectroCo, AquaCo and TopUpNet
- When totals are shown
- Then failures are listed per biller

**Scenario 3 — Consistency**
- Given the same data
- When totals and ledger entries are compared
- Then they agree (totals come from the same records, not separate counters)

**Scenario 4 — Empty day**
- Given a day without payments
- When requested
- Then zero totals are returned

---

## 4. Priority Matrix

Priorities are those of the brief (§3.2). Reasons are the team's explanation.

| ID | User Story | Priority | Reason |
|---|---|---|---|
| FR-1 | US-01 Customer registration with basic level | Must | Without accounts there are no wallets or payments |
| FR-2 | US-02 Upgrade to verified | Should | Raises limits to 30,000 EGP; system works with basic level only |
| FR-3 | US-03 View balances and history | Must | Customers must see available and held money |
| FR-4 | US-04 Top up wallet | Must | Wallet needs funds before any payment |
| FR-5 | US-05 Ledger-based balances | Must | Foundation of money correctness |
| FR-6 | US-06 Manage billers and services | Must | Catalog must be maintainable |
| FR-7 | US-07 Browse billers and fields | Must | Customer must know what to enter |
| FR-8 | US-08 Bill inquiry with fee and total | Must | Customer must see the total before paying |
| FR-9 | US-09 Pay a bill from wallet | Must | Core purpose of PayLink |
| FR-10 | US-10 Idempotent requests | Must | Prevents double charges |
| FR-11 | US-11 Enforced life cycle | Must | Prevents invalid states and unsafe money handling |
| FR-12 | US-12 Hold before biller call | Must | Prevents overspending and unreceived charges |
| FR-13 | US-13 Timeout → Unknown, re-query | Must | Avoids wrong charges or refunds on uncertain outcomes |
| FR-14 | US-14 TopUpNet callbacks | Must | Needed for mobile top-up; duplicates must be harmless |
| FR-15 | US-15 At least 3 billers | Must | Minimum scope of the project |
| FR-16 | US-16 Fee rules | Must | Revenue and correct totals |
| FR-17 | US-17 Agent payments and commission | Should | Valuable agent channel, not needed for basic operation |
| FR-18 | US-18 Limit rejections | Must | Regulatory/safety limit enforcement |
| FR-19 | US-19 Velocity rule | Should | Extra fraud protection |
| FR-20 | US-20 Support payment search | Must | Support cannot work without it |
| FR-21 | US-21 Block/unblock account | Should | Manual fraud response |
| FR-22 | US-22 SMS and push on completion/failure | Must | Receipt and failure explanation for customers |
| FR-23 | US-23 Notification retry | Should | Improves delivery reliability |
| FR-24 | US-24 Edit fees/limits without redeploy | Should | Operational flexibility |
| FR-25 | US-25 Audit log | Must | Traceability of all money and admin actions |
| FR-26 | US-26 Daily reconciliation | Should | Detects discrepancies with billers |
| FR-27 | US-27 Refund of completed payment | Could | Nice-to-have support workflow |
| FR-28 | US-28 Admin daily totals | Could | Reporting, not needed for operation |

> **Count:** Must = 19 (FR-1, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 18, 20, 22, 25), Should = 7 (FR-2, 17, 19, 21, 23, 24, 26), Could = 2 (FR-27, 28). Total 28.

---

## 5. Non-Functional Requirements

The six expected NFRs and their targets are taken from the brief (§3.3, quality-target table). Verification methods are the team's proposal.

| ID | Quality | Requirement | Target (Brief) | Verification |
|---|---|---|---|---|
| NFR-1 | Correctness | Money is never duplicated or lost; balances stay valid | **Zero double charges and zero negative balances** in the concurrency and duplicate tests | Automated tests for hard case 1 (duplicate request), hard case 4 (simultaneous payments), hard case 6 (duplicate callback); after each test assert: one charge per idempotency key and no wallet with a negative balance |
| NFR-2 | Performance | System handles high load against the mock billers | **100 payments per second sustained for 1 minute** against the mock billers | Load test (e.g. k6/NBomber) sending 100 payments/s for 60 s against mock billers; the report shows the achieved rate (D-20) |
| NFR-3 | Resilience | One biller's failure does not affect the others | **A biller outage does not stop payments to other billers** | Integration test: make one mock biller fail or hang; payments to the other billers continue and complete normally |
| NFR-4 | Modifiability | New billers or biller changes are isolated | **Adding a biller touches only the Biller Integration module and configuration** | Demonstrate adding a new mock biller; the diff touches only the integration module and configuration. Later reused for the ElectroCo v2 change request |
| NFR-5 | Auditability | Every money movement is traceable | **100% of money movements have an audit record with who, when and why** | Test that every ledger entry has at least one corresponding audit record containing who, when and why; 100% of ledger entries must have audit coverage. |
| NFR-6 | Testability | Domain logic is covered by automated tests | **At least 70% line coverage on domain logic, measured in CI** | Coverage tool in the GitHub Actions pipeline; the build fails below 70% on the domain-logic scope (D-22) |

No additional NFRs were added beyond the brief's six, to avoid unsupported requirements.

---

## 6. Ambiguities, Questions and Decisions

> The brief explicitly states the facts in the "Brief says" column. **Decisions are team decisions, not official requirements.** Items marked ⚑ should be confirmed by the instructor (see Requirements Review).

| ID | Question / ambiguity | Brief says | Why it matters | Decision (team) | Reason |
|---|---|---|---|---|---|
| D-01 ⚑ | FR-27 allows refunding a **Completed** payment, but §2.5 says Completed is **final** and Refunded is reached only from Failed. How is this modelled? | Completed, Rejected, Refunded are final; Refund = "returning held or charged money … after a failed or cancelled payment" | Conflicts with the state diagram and could break "no other transitions" (FR-11) | The payment stays **Completed**. An approved refund is a separate refund record with its own ledger entries; the state machine is not extended | Keeps FR-11 and the §2.5 table intact; FR-27 is only "Could" |
| D-02 ⚑ | What does the daily limit count: amount only or amount + fee? Which payments count? What is a "day"? | "5,000 EGP per day" / 30,000; "basic accounts may pay at most 5,000 EGP per day" | Decides accept/reject at the boundary | Counts the **bill amount** (not the fee) of the day's payments that are Completed, in-flight (FundsHeld, SentToBiller, Unknown). Failed/Rejected/Refunded don't count. A day is a calendar day in Africa/Cairo time. Top-ups do not count | In-flight money may still be spent, so it must count; failed payments return funds. Top-ups are not "payments" |
| D-03 ⚑ | Does 5–10,000 EGP apply to the bill amount or total with fee? Relation to biller catalog min/max (FR-6)? Inclusive bounds? | "Minimum and maximum single payment 5 EGP and 10,000 EGP"; catalog has min/max amounts per service | Boundary tests | Applies to the **bill amount**, bounds inclusive; both the global range and the service's catalog range must be satisfied. Violations → Rejected with a clear reason | Fee is PayLink's charge, not part of the payment; both limits are explicit in the brief |
| D-04 | FR-2: who upgrades a customer and how? Is there a downgrade? | "A customer can be upgraded to verified, which raises limits" | Actor, authorisation, audit | A support employee or admin performs the upgrade (audited). No identity-document workflow and no downgrade are specified | The brief gives no verification process; stay minimal |
| D-05 | §2.2 mentions "login" but no FR covers authentication, and FR-1 does not say what identifies a customer. Are agents/admins/support registered the same way? | "A customer can register"; "The system identifies Sara" | Needed for identity, roles, and tests | Customers are identified by a unique phone number (also used for SMS) and authenticated with credentials; roles: customer, agent, admin, support. Agent/admin/support accounts are created by an admin. Authentication is a supporting capability, not an extra FR | Required to satisfy FR-1, FR-3, FR-6, FR-20; does not add a business rule |
| D-06 ⚑ | FR-17: whose wallet is debited when an agent pays "on behalf of a customer"? How does agent cash top-up (FR-4) work financially? | "pay on behalf of a customer"; commission "credited to the agent's wallet"; top-up "simulated card or agent cash" | Money flow and ledger | The **customer's wallet** is debited; the agent is recorded on the payment and earns commission. Agent cash top-up is simulated: the customer's wallet is credited and the agent is recorded, with no debit of the agent's wallet | Matches "pays on behalf" and the simulation wording; keeps the agent wallet purely for commission |
| D-07 | Idempotency details: key scope, same key with different content, missing key, in-flight duplicates, retention | "A repeated request with the same idempotency key returns the original result" | Prevents double charges and ambiguous behaviour | Key is required on pay requests and scoped per account. Same key + same content → original result (also when still in progress). Same key + different content → conflict error, no charge. Retention is not time-limited in Phase 1 | Strictest interpretation of "one payment, one charge"; no retention rule exists in the brief |
| D-08 ⚑ | TopUpNet is asynchronous. Does the 10 s timeout apply to the "accepted" reply? What if no callback ever arrives? | "Replies 'accepted' first, then calls back minutes later"; timeout 10 s "for live billers"; Unknown only after "no answer within the timeout" | Unbounded wait vs. money held forever | The 10 s timeout applies to TopUpNet's initial reply ("accepted"). After "accepted" the payment stays **SentToBiller** until the callback. If the callback never arrives, it is resolved by reconciliation/support. No new waiting limit is introduced | Avoids inventing numbers; follows the §2.5 table exactly (SentToBiller → Unknown only on no answer) |
| D-09 ⚑ | How is a payment "re-queried" for billers whose contract (§2.4) specifies no status query? | "re-queried up to 3 times"; contracts list inquiry/payment/callback only | Retry design | Re-query uses the biller's inquiry/status mechanism with the **same unique payment reference**; where a biller offers none, the payment simply waits for callback or reconciliation. The retry applies to live billers (ElectroCo, AquaCo); the mock billers must support status by reference | Using the same reference prevents double payment |
| D-10 | When do the 1, 5 and 15 minutes start? | "re-queried up to 3 times (after 1, 5 and 15 minutes)" | Test timing | Offsets are measured from the moment the payment became **Unknown** (t+1, t+5, t+15 min) | Simplest reading; configurable |
| D-11 ⚑ | Does reconciliation only report, or also resolve Unknown payments? | FR-26: produces a report; §2.5: Unknown → Completed/Failed via "settlement file" / "reconciliation finds no payment" | Gap between FR-26 and the life cycle | Reconciliation **reports all differences** and **also resolves Unknown payments** as §2.5 defines. It never changes Completed/Failed/Refunded payments or moves money for them | Consistent with the life cycle and hard case 7 |
| D-12 | Which difference types are reported? | Hard case 7 covers "listed but PayLink has Failed" | Report content | Types: settled-but-Failed, settled-but-unknown-to-PayLink, amount mismatch, Completed-in-PayLink-but-missing-from-file | These are the natural mismatches of "comparing"; reporting only, no automatic correction |
| D-13 ⚑ | Rounding for percentage fee (1.5%) and commission (40%) | "exact decimal types"; "1.5% … minimum 1 EGP"; "40% of the service fee" | Fees must be reproducible to the piaster | Results are rounded to 2 decimals, half-up, after computing the exact decimal result; minimum 1 EGP applied after rounding | Brief gives no rounding mode |
| D-14 | Tier boundary and promotion semantics | "2 EGP up to 200 EGP, 4 EGP above"; "fee is 0 for one chosen biller (configurable start and end dates)" | Boundary tests | 200.00 → 2 EGP; above 200.00 → 4 EGP. One promotion biller at a time; start and end dates inclusive; promotion fee 0 means commission 0 | "up to" is inclusive; "one chosen biller" |
| D-15 | When is the fee fixed: at inquiry or at payment? Is it included in the hold and in failure release? | Example: hold 352.50 EGP (amount + fee); fee income credited on completion | Money consistency | The fee is **recalculated at payment time**. The hold = amount + fee; on failure the full held amount is released; fee income is credited only on completion | Matches §2.2 steps 3, 5, 7 |
| D-16 | Bill inquiry for billers with no bill: TopUpNet (top-up amount) and NetCo (no live inquiry). Can a bill be partly paid? | "Inquiry by meter number"; NetCo "No live inquiry"; AquaCo "rejects payments above the bill amount" | FR-8 applicability | For ElectroCo/AquaCo, the payment amount is the inquired bill amount. For TopUpNet/NetCo, the customer enters the amount and PayLink shows amount, fee and total (no biller inquiry) | The brief has no partial-payment rule |
| D-17 ⚑ | Velocity rule: which attempts count, window type, and relation to manual block | "More than 5 payments in 60 seconds … blocked for 10 minutes" | Exact trigger | Counts payment requests received from the account (excluding idempotent repeats) in a rolling 60-second window; the 6th triggers the block. Velocity block is separate from manual block; support unblock (FR-21) may lift both | Rolling window is the usual reading; repeats are not new payments |
| D-18 | Notification retry count/timing; push; which events | "retried 3 times, then marked undelivered"; FR-22 SMS **and** push on completion/failure | Test expectations | The brief explicitly requires failed **SMS/email** notifications to be retried 3 times after the initial attempt and then marked undelivered. The team will apply the same retry policy to **push notifications** for consistency unless the instructor specifies otherwise. Notification failure never changes payment state. The "being processed" message for Unknown (hard case 2) is returned in the API response, not as an SMS | Brief is silent on push retry and intervals; hard case 5 requires independence |
| D-19 | Scope of FR-24 "fee and limit values" | §2.6 says all rule values go in configuration | What must be editable at runtime | Runtime-editable: fees (fixed, percentage, minimum, tiers), promotion biller/dates, daily limits, single-payment min/max. Velocity thresholds, timeouts and retry schedule are configuration values changed by configuration change | Matches the FR wording; others remain config per §2.6 |
| D-20 | NFR-2 "100 payments per second": measured how? | "100 payments per second sustained for 1 minute against the mock billers" | Pass/fail criterion | Counted as payment requests accepted and processed by PayLink (to a non-Initiated state) per second over 60 s with no double charge or negative balance. No latency target is invented | Asynchronous billers cannot complete within the same second |
| D-21 | Audit "who" for system actions; "why" | "who, when and why" | NFR-5 completeness | "Who" = user id or system component (callback, retry, reconciliation); "why" = reason/cause code (e.g. "biller confirmed", "timeout") | Money moves without a human actor |
| D-22 | Scope of "domain logic" for 70% coverage | "70% line coverage on domain logic" | CI threshold | Domain logic = domain/application layers of all modules (entities, state machine, fee rules, fraud rules, ledger logic); excludes controllers, migrations and generated code | Industry usual meaning |
| D-23 | Rejected vs. request-validation errors | Rejected = fraud check fails or funds insufficient | Which payments get a record | Limit, velocity, blocked-account and insufficient-funds failures create a **Rejected** payment. Malformed requests, missing fields, disabled biller or failed inquiry return an error without creating a payment | Keeps Rejected exactly as in §2.5 |
| D-24 | Late/contradicting callback or confirmation (e.g. "success" after Failed/Refunded) | Transitions not in §2.5 are not allowed | Possible money inconsistency | No transition; event is logged and flagged for support review | Respects FR-11 without silently changing money |
| D-25 | NetCo optional | "NetCo batch is optional" | Scope | Not implemented in Phase 1/2 baseline; design must not prevent it | Brief marks it optional |
| D-26 | Effect of blocking on in-flight payments and on non-payment actions | Fraud check "whether the account is blocked" | Scope of blocking | Blocking only prevents **new payments**; in-flight payments continue; viewing wallet and top-ups remain possible | The brief ties blocking only to the payment fraud check |

---

## 7. Requirements Traceability

**Module key:** AW = Accounts and Wallet · BC = Biller Catalog · PP = Payment Processing · BI = Biller Integration · FC = Fees and Commissions · NT = Notifications · FR* = **Fraud Checks (extra module)** · RC = **Reconciliation (extra module)**

| FR | User Story | Acceptance Criteria | Primary module | Supporting modules |
|---|---|---|---|---|
| FR-1 | US-01 | US-01 S1–S3 | AW | — |
| FR-2 | US-02 | US-02 S1–S3 | AW | FR* (limits) |
| FR-3 | US-03 | US-03 S1–S3 | AW | — |
| FR-4 | US-04 | US-04 S1–S3 | AW | — |
| FR-5 | US-05 | US-05 S1–S4 | AW | PP |
| FR-6 | US-06 | US-06 S1–S4 | BC | — |
| FR-7 | US-07 | US-07 S1–S3 | BC | — |
| FR-8 | US-08 | US-08 S1–S4 | PP | BC, BI, FC |
| FR-9 | US-09 | US-09 S1–S4 | PP | AW, BI, FC, FR*, NT |
| FR-10 | US-10 | US-10 S1–S4 | PP | — |
| FR-11 | US-11 | US-11 S1–S4 | PP | — |
| FR-12 | US-12 | US-12 S1–S4 | PP | AW |
| FR-13 | US-13 | US-13 S1–S4 | BI | PP |
| FR-14 | US-14 | US-14 S1–S5 | BI | PP |
| FR-15 | US-15 | US-15 S1–S5 | BI | BC |
| FR-16 | US-16 | US-16 S1–S5 | FC | — |
| FR-17 | US-17 | US-17 S1–S5 | FC | PP, AW |
| FR-18 | US-18 | US-18 S1–S4 | **FR*** (extra) | PP |
| FR-19 | US-19 | US-19 S1–S4 | **FR*** (extra) | PP |
| FR-20 | US-20 | US-20 S1–S4 | PP | — |
| FR-21 | US-21 | US-21 S1–S4 | AW | **FR*** (extra) |
| FR-22 | US-22 | US-22 S1–S4 | NT | PP |
| FR-23 | US-23 | US-23 S1–S4 | NT | — |
| FR-24 | US-24 | US-24 S1–S4 | FC | **FR*** (extra) (limits) |
| FR-25 | US-25 | US-25 S1–S4 | Cross-cutting (AW ledger; PP; all modules) | — |
| FR-26 | US-26 | US-26 S1–S4 | **RC** (extra) | PP, BI |
| FR-27 | US-27 | US-27 S1–S5 | AW | PP |
| FR-28 | US-28 | US-28 S1–S4 | PP | FC |

Notes: the brief defines no module for auditing or reporting; FR-25 is treated as cross-cutting and FR-28 as reads over Payment Processing and Fees/Commissions data. Fraud Checks and Reconciliation are marked *(extra)* in the brief (§3.1) but FR-18, FR-19 and FR-26 still carry priorities in the table, so they are in scope.

---

## 8. Requirements Coverage Check

- [x] At least 25 user stories (28: US-01 to US-28)
- [x] FR-1 through FR-28 covered (one user story per FR)
- [x] Every user story has acceptance criteria
- [x] Acceptance criteria use Given / When / Then
- [x] Priorities preserved (19 Must, 7 Should, 2 Could)
- [x] At least 6 measurable NFRs (NFR-1 to NFR-6)
- [x] Ambiguities documented (D-01 to D-26)
- [x] Decisions documented (Section 6)
- [x] Requirements are traceable to modules (Section 7)
- [x] No numerical business rules were changed
- [x] No unsupported features were introduced (supporting capabilities such as authentication are flagged as decisions)

---

## Requirements Review

### Ambiguities that still need instructor clarification (⚑)
1. **FR-27 vs. final states (D-01):** may a Completed payment be "refunded" without a state change?
2. **Daily limit and single-payment limit basis (D-02, D-03):** amount or amount + fee; which states count; day boundary.
3. **TopUpNet with no callback (D-08)** and **re-query mechanism for billers with no status call (D-09).**
4. **Reconciliation scope (D-11):** does it also resolve Unknown payments?
5. **Rounding rule (D-13).**
6. **Velocity counting (D-17).**
7. **Agent payment money flow (D-06).**

### Assumptions we made
All decisions D-01 to D-26. The most influential: Africa/Cairo day boundary, the customer's wallet is debited for agent payments, notification retries = 3 after the initial attempt, NetCo not implemented, authentication by phone number and credentials.

### Potential inconsistencies in the brief
- **Points:** Phase 2 is shown as 70 points in the overview table but 60 points in the deliverables table. The grading table suggests 70 includes the 10-point individual discussion (60 + 10), but the brief does not say so explicitly.
- **FR-27 vs. §2.5:** Completed is final, but FR-27 refunds completed payments.
- **"Refund" definition:** includes "charged money" while Refunded is only reachable from Failed.
- **Hard case 2** requires telling the customer a payment is "being processed", but no FR or notification covers it.
- **FR-22/23:** push is required in FR-22 but only SMS/email are mentioned in the retry rule.
- **§3.3 layout:** FR-17 to FR-28 appear under the "Non-functional requirements" heading; they are functional requirements (the table continues from §3.2).
- **Module count:** "minimum 6" modules while 8 are listed, two marked extra, yet FR-18/19/26 are normal requirements.
- **Fee 0 during promotion vs. commission:** commission as 40% of the fee becomes 0; the brief does not say whether agents are compensated otherwise.

### Final statement
FR-1 through FR-28 are all covered by user stories US-01 to US-28 with Given/When/Then acceptance criteria, brief priorities and numerical values preserved, and every open point recorded as a team decision rather than an official requirement. Every user story was cross-checked against its original FR text.
