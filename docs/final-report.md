# PayLink — Final Project Report

**Course Project:** PayLink Utility Bill Payment & Digital Wallet Backend  
**Date:** 18 December 2026  
**Tech Stack:** ASP.NET Core 9 · PostgreSQL 17 · RabbitMQ 4.1 · Docker Compose · GitHub Actions · Vanilla JS Web GUI  
**Status Note:** This report strictly reflects the actual source code, real verification runs performed on 18 December 2026, and documented team decisions. Unverified items (live Docker/Postgres/RabbitMQ integration run, live GitHub Actions run, 100 req/s load test, demo video recording, and ADR-004 sign-off) are explicitly labelled rather than claimed complete.

---

## 1. Executive Summary

PayLink is a utility bill-payment and digital wallet backend enabling customers in Egypt to pay electricity (**ElectroCo**), water (**AquaCo**), and mobile top-up (**TopUpNet**) bills in EGP from an immutable, ledger-backed wallet, either directly or through **Agents**.

The implemented system prioritizes **money safety**, **protocol isolation**, **auditability**, and **operational resilience**:
- **Exact decimal arithmetic** (`numeric(19,2)` in PostgreSQL, `decimal` in C#) with half-up rounding (Decision D-13).
- **Ledger as single source of truth** — balances are always computed by summing `ledger_entries`; no mutable `balance` column exists. PostgreSQL triggers in migration `006` enforce append-only behavior on both `ledger_entries` and `audit_logs`.
- **Idempotency & concurrency control** — `Idempotency-Key` uniqueness and `SELECT ... FOR UPDATE` wallet row locks prevent double charges and negative balances.
- **State-machine lifecycle** — 8 states and 9 transitions from brief §2.5 enforced via the State pattern; `Unknown` payments are never refunded automatically.
- **Event-driven side effects** — Notifications and Reconciliation consume durable events published via a transactional PostgreSQL outbox to RabbitMQ (`paylink.events`), with retry/dead-letter queues and a polling fallback when no broker is configured.
- **Full role-based web GUI** (`gui/PayLink.Gui`) covering Customer, Agent, Support, and Admin workflows.

### Snapshot of Verified Facts (18 December 2026)

| Metric | Verified Value | Scope / Caveat |
|---|---|---|
| Migrations | 8 SQL scripts (`001`–`008`) | **22 application tables** + `schema_migrations` (23 total) |
| Build (`PayLink.slnx`, Release) | **0 Warnings, 0 Errors** | Verified on .NET SDK 10.0.404 targeting `net9.0` |
| Build (`PayLink.Gui`, Release) | **0 Warnings, 0 Errors** | 16 JS files pass `node --check` (0 errors) |
| Unit Tests (`dotnet test`, Release) | **250 Passed, 0 Failed, 74 Skipped** (324 total, 8 s) | 71 DB/API + 3 RabbitMQ tests skipped (no Docker running) |
| Domain-Logic Line Coverage | **86.3%** (227 / 263 lines) | Passes ≥ 70% CI gate (`scripts/check-coverage.py`) |
| Overall Code Coverage | **26.0%** line (973 / 3,741), 18.4% branch | Unit-test run only; integration tests excluded |
| `dotnet format --verify-no-changes` | **Failed** (whitespace) | `src/PayLink.Api/Fraud/FraudDataReader.cs` lines 32–33 |
| Live CI/CD Run / Load Test / Video | **Not verified / not recorded** | Must be completed manually before grading |

### Team Roles

> **Honest note:** Complete team member names and role assignments are **not stored in the repository**. Only Abdelrahman (provider of the shared Phase 1 Claude log) and a generic "Member 4" reference appear in `docs/prompt-log.md`. Fill in the table below manually before submitting.

| Member Name | Assigned Role / Modules Owned | Confirmed? |
|---|---|---|
| *(To be completed by team)* | *(e.g. Architecture / Payments & Wallet / Billers / QA & Docs)* | ☐ |

---

## 2. Requirements & Implemented Scope

All **28 functional requirements** (FR-1 to FR-28: 19 Must, 7 Should, 2 Could) are specified with user stories and Given/When/Then criteria in `docs/requirements.md`.

| Area | FRs | Implementation Status in Code | Key Files |
|---|---|---|---|
| Auth, Roles & Verification | FR-1, FR-2 | **Implemented** — PBKDF2-SHA256 (210k), HS256 JWT (BCL-only), lockout (5 fails / 15 min), rate limit (20/min/IP), `token_version` revocation, Basic/Verified workflow | `Security/*.cs`, `migrations/006_authentication.sql` |
| Wallets & Ledger | FR-3, FR-4, FR-5 | **Implemented** — ledger-computed available/held balances, `SIMULATED_CARD` & `AGENT_CASH` top-ups, row-locked holds/captures/releases, append-only triggers | `Wallets/*.cs`, `migrations/001`, `006` |
| Biller Catalog | FR-6, FR-7 | **Implemented** — public active list & detail; admin CRUD, enable/disable, field regex validation | `Catalog/*.cs`, `migrations/002` |
| Payments & Lifecycle | FR-8 to FR-12 | **Implemented** — inquiry with fee, D-16 bill-amount enforcement, idempotency, 8-state machine, hold-before-call | `Payments/PaymentService.cs`, `PaymentState.cs` |
| Biller Reliability & Callbacks | FR-13 to FR-15 | **Implemented** — 10 s timeout → `UNKNOWN`, `RecoveryWorker` (+1/+5/+15 min re-query), TopUpNet async callback (`X-Callback-Token`), 3 biller adapters (ElectroCo v2, AquaCo XML, TopUpNet REST) | `Billers/*.cs`, `Payments/PaymentRecovery.cs` |
| Fees, Commissions & Agent | FR-16, FR-17 | **Implemented** — Fixed, Percentage (half-up, min), Tiered, zero-fee Promotion; 40% commission; `/api/agent/payments` | `Fees/FeeCalculator.cs`, `Payments/PaymentEndpoints.cs` |
| Fraud Checks & Blocking | FR-18, FR-19, FR-21 | **Implemented** — Chain of Responsibility: blocked → velocity (5/60 s → 10 min block) → single min/max → daily limit (Cairo day); unblock resets velocity window | `Fraud/*.cs`, `migrations/004` |
| Support & Notifications | FR-20, FR-22, FR-23 | **Implemented** — lookup by reference with event timeline; SMS/push outbox via RabbitMQ, 1 + 3 retries then `UNDELIVERED` | `Notifications/*.cs`, `Messaging/*.cs` |
| Runtime Config, Audit & Reports | FR-24, FR-25, FR-28 | **Implemented** — `/api/admin/config/*`, append-only `audit_logs` via `AuditWriter`, filterable `/api/admin/audit-logs`, `/api/admin/stats/daily` | `Fees/AdminConfig*.cs`, `Audit/*.cs`, `migrations/008` |
| Reconciliation | FR-26 | **Implemented** — CSV upload (`202` async, max 1 MB / 10k rows, duplicate `409`), 5 mismatch types, Cairo business date | `Reconciliation/*.cs`, `migrations/005` |
| Refunds of Completed Payments | FR-27 | **Implemented** — customer request + support approve/decline; per D-01 payment stays `COMPLETED`, separate `refunds` row + ledger entries | `Payments/RefundService.cs`, `RefundEndpoints.cs`, `migrations/007` |
| Optional Batch Biller (`NetCo`) | D-25 | **Not implemented (optional)** — seeded `DISABLED` in catalog; no adapter | `migrations/002` |

### Six Non-Functional Requirements (Brief §3.3)

| NFR | Target | Current Evidence & Honest Gap |
|---|---|---|
| NFR-1 Correctness | Zero double charges & zero negative balances | Row locking + idempotency + automated tests for hard cases 1, 4, 6; **must re-run with real Postgres in CI** |
| NFR-2 Performance | 100 payments/s sustained for 60 s | **Not executed.** No k6/NBomber result exists in repository |
| NFR-3 Resilience | One biller outage does not block others | Separate typed `HttpClient` per adapter (`BillerRegistration.cs`), 10 s timeout → `NoAnswer`; full outage test requires running mock stack |
| NFR-4 Modifiability | Adding/changing a biller touches only Biller Integration + config | **Demonstrated** by ElectroCo v1 → v2 rewrite (`docs/electroco-v2.md`) and `NewBillerTests.cs` |
| NFR-5 Auditability | 100% of money movements audited (who, when, why) | Shared `AuditWriter` inside caller transactions + DB append-only trigger (`006`) |
| NFR-6 Testability | ≥ 70% domain-logic line coverage in CI | **86.3%** verified locally on unit tests; CI gate enforced by `scripts/check-coverage.py` |

---

## 3. Architecture & Data Design

PayLink follows a **layered modular monolith** (`ADR-001`) with **synchronous interfaces for atomic money decisions** and **asynchronous durable events for side effects** (`ADR-002`), backed by **logical data ownership in one PostgreSQL database** (`ADR-003`).

```
[Web GUI :5300] ──/api/*──► [PayLink.Api :5100]
                              ├─ Security / Auth (PBKDF2 + HS256 JWT)
                              ├─ Wallets & Ledger (FOR UPDATE + append-only)
                              ├─ Catalog (billers, services, regex rules)
                              ├─ Payments & Refunds (State machine + Idempotency)
                              ├─ Fees & Fraud (Strategy, Factory, Chain)
                              ├─ Biller Adapters ──► [MockBillers :5200]
                              │     ├─ ElectroCo v2 (HMAC-SHA256 JSON, piasters)
                              │     ├─ AquaCo (SOAP-style XML)
                              │     └─ TopUpNet (Async REST + callback)
                              └─ PostgreSQL Outbox ──► [RabbitMQ :5672]
                                    ├─ paylink.notifications (+ .retry, .dead)
                                    └─ paylink.reconciliation (+ .retry, .dead)
```

### Database Schema (22 Application Tables + `schema_migrations`)

- **Accounts & Wallet:** `users`, `wallets`, `ledger_entries` (append-only trigger), `holds`, `verification_requests`
- **Catalog:** `billers`, `biller_services`
- **Payments:** `payments`, `idempotency_records`, `payment_events`, `refunds`
- **Fees & Fraud:** `fee_rules`, `fee_promotions`, `limit_settings`, `commissions`
- **Notifications & Reconciliation:** `notifications`, `settlement_files`, `settlement_records`, `reconciliation_items`
- **Cross-Cutting / Messaging:** `audit_logs` (append-only trigger, `AuditWriter` only), `outbox_messages`, `processed_messages`

### Architecture Decision Records (ADRs)

| ADR | Decision | Status | Evidence |
|---|---|---|---|
| **ADR-001** | Layered modular monolith first; evolve Notifications & Reconciliation | **Accepted** (team, 14 Dec 2026) | `docs/adr/ADR-001-architecture-style.md` |
| **ADR-002** | Sync core transactions + async durable events for side effects | **Accepted** (team, 14 Dec 2026) | `docs/adr/ADR-002-module-communication.md` |
| **ADR-003** | Logical data ownership in one DB; amended for `AuditWriter`, `Outbox`/`Inbox`, and migrations `006`–`008` | **Accepted** (team, 14 Dec 2026; amended 14/17/18 Dec) | `docs/adr/ADR-003-data-ownership.md` |
| **ADR-004** | RabbitMQ with transactional outbox, 10 s TTL retry, DLQ, polling fallback | **Proposed** (awaiting explicit team acceptance) | `docs/adr/ADR-004-rabbitmq-messaging.md` |

> **Academic integrity:** ADR-004 is fully implemented in code (`src/PayLink.Api/Messaging/`), `docker-compose.yml`, and CI, yet remains labelled **Proposed** because no explicit team sign-off record exists in the repository.

---

## 4. ElectroCo API v2 Integration (Change Request)

To validate NFR-4 (modifiability), ElectroCo was migrated to a project-defined v2 contract (`docs/electroco-v2.md`; no official external spec was provided in the brief):
- **Paths & fields renamed:** `v2/inquiries`, `v2/payments`, `v2/payments/{reference}` using `subscriber_meter_id`, `merchant_reference`, `amount_due_piasters`, `amount_piasters`, `transaction_status`, and `response_code`.
- **Integer piasters:** `ElectroCoMoney` converts decimal EGP ↔ integer `Int64` piasters (rejecting >2 decimal places, negatives, and overflow) with zero floating point.
- **Request signing:** Every request includes `X-ElectroCo-Timestamp` (UTC Unix seconds, ±300 s window) and `X-ElectroCo-Signature` (`HMAC-SHA256` over 5-line canonical string: method, decoded path, query, timestamp, `SHA256(body)`), verified in constant time by `ElectroCoV2Mock`.
- **Isolation:** **Zero changes** were needed in `PaymentService`, wallets, ledger, fees, fraud, notifications, reconciliation, or database migrations.
- **Limitation:** No nonce-based replay cache exists inside the 300 s clock-skew window.

---

## 5. Five Design Patterns (Genuine Evidence Only)

Full details and complete code excerpts appear in `docs/design-patterns.md`. Per `docs/testing/TDD_EVIDENCE.md`, `paylink-day15-patches/` timestamps are seconds apart (no `.git` history exists in the ZIP), so only **Strategy** has a genuine pre-pattern `switch` refactoring diff (`0007`). The remaining four patterns document actual stubs/direct implementations without inventing fake "before" code.

### 5.1 State — Payment Lifecycle (`src/PayLink.Api/Payments/PaymentState.cs`)
- **Problem:** Enforce only the 9 transitions of brief §2.5; prevent illegal jumps (especially `Unknown → Refunded`).
- **Original / Evidence:** Failing stub in patch `0002` (`throw new NotImplementedException()`) → state subclasses in `0003`.
- **AI Refactoring & Rejection:** Stateless singleton classes (`InitiatedState`, `FundsHeldState`, `SentToBillerState`, `UnknownState`, `FailedState`, `CompletedState`, `RejectedState`, `RefundedState`). Rejected an AI proposal to add a `SentToBiller → SentToBiller` self-transition for TopUpNet `"accepted"` (not in brief §2.5).
- **Critique:** Zero per-call allocation, illegal transitions fail fast with `InvalidTransitionException`, `UnknownState` documents why `HoldReleased` is absent. Minor trade-off: `PaymentState.For` centralizes enum mapping.
- **Final Code:** `Handle(trigger)` delegates to `Next(trigger)` and throws `InvalidTransitionException` on `null`. `Completed`, `Rejected`, and `Refunded` set `IsFinal => true`.

### 5.2 Strategy — Fee Calculation (`src/PayLink.Api/Fees/FeeCalculator.cs`)
- **Problem:** Calculate Fixed, Percentage (half-up, min), Tiered, and zero-fee promotion pricing cleanly.
- **Original Code (genuine diff, patch `0007`):** A procedural `switch (rule.Type)` inside `FeeCalculator.Fee(...)` handling promotion check + `"Fixed"`, `"Percentage"`, `"Tiered"` inline.
- **AI Refactoring:** Replaced the `switch` with `IFeeStrategy` implementations (`FixedFee`, `PercentageFee`, `TieredFee`, and a `PromotionFee` wrapper in patch `0007`).
- **Critique & Improvement:** Patch `0007` wrapped a strategy in `PromotionFee`; final production code simplified that into a clean `promotionActive ? 0m : FeeStrategyFactory.Create(rule).Calculate(amount)` check backed by PostgreSQL tables. Minor caveat: `!` null-forgiving operators rely on DB constraints/admin validation.
- **Final Code:** `FixedFeeStrategy`, `PercentageFeeStrategy` (`MidpointRounding.AwayFromZero`), `TieredFeeStrategy`, and `FeeCalculator.CalculateCommission` (40%, half-up).

### 5.3 Factory — Fee Strategies & Biller Adapters (`FeeCalculator.cs`, `IBillerAdapter.cs`)
- **Problem:** Decouple callers (`PaymentService`, inquiry, recovery) from concrete fee strategies and biller adapter classes (NFR-4, hard case 8).
- **Original / Evidence:** Implemented directly with tests (`FeeCalculatorTests.cs`, `NewBillerTests.cs`); no pre-factory code exists.
- **AI Implementation:** `FeeStrategyFactory.Create(FeeRule)` constructs strategies from stored rows; `BillerAdapterFactory(IEnumerable<IBillerAdapter>)` resolves adapters by `billers.adapter_key` via DI (`BillerRegistration.AddBillers()`).
- **Critique:** Cleanly isolates new billers (`NewBillerTests.cs` confirms zero edits to `PaymentService`). Trade-offs: `FirstOrDefault` linear scan (fine at small catalog size) and explicit one-line registration per biller in `BillerRegistration.cs`.

### 5.4 Adapter — External Biller Protocols (`src/PayLink.Api/Billers/`)
- **Problem:** Unify three incompatible protocols (ElectroCo HMAC-signed JSON/piasters, AquaCo SOAP-style XML, TopUpNet async REST + callback) behind `IBillerAdapter`.
- **Original / Evidence:** v1 C# source is not in the archive; `docs/electroco-v2.md` documents the real v1 → v2 wire-contract evolution.
- **AI Refactoring:** Created `ElectroCoMoney`, `ElectroCoRequestSigner`, `ElectroCoV2Contract`, and rewrote `ElectroCoAdapter`. All adapters inherit `HttpBillerAdapter`, converting timeouts, HTTP errors, and malformed payloads into **`NoAnswer`** (never `Refused`).
- **Critique:** Proven modifiability (zero edits outside `Billers/` for v2) and bulkhead isolation (one `HttpClient` per adapter). Limitation: v2 schema is project-defined and lacks nonce replay protection.

### 5.5 Chain of Responsibility — Fraud & Limit Checks (`src/PayLink.Api/Fraud/FraudChain.cs`)
- **Problem:** Run ordered checks — blocked account → velocity (5 in 60 s) → single amount → daily limit — short-circuiting on the first rejection.
- **Original / Evidence:** Failing stub in patch `0008` (`FraudChecks.cs`) → linked chain in `0009`.
- **AI Implementation & Fix:** `FraudRule.Then(next)` composes `BlockedAccountRule → VelocityRule → SingleAmountRule → DailyLimitRule` over a single immutable `FraudContext`. On 18 Dec, migration `004_velocity_reset.sql` fixed a real bug where unblocking a user didn't reset the rolling 60 s velocity window.
- **Critique:** Small, pure, deterministic rules; easy to reorder. Trade-off: returns only the first failing reason (matching brief §2.5).

---

## 6. Verification, Testing & Coverage Results

### 6.1 Actual Execution on 18 December 2026 (Local Offline Run, No Docker)

Executed using .NET SDK `10.0.404` targeting `net9.0`, local NuGet cache, TRX logger, and Coverlet `XPlat Code Coverage` (PostgreSQL and RabbitMQ were **not** running in this session):

| Suite / Check | Result | Notes |
|---|---|---|
| `dotnet build PayLink.slnx -c Release` | **PASS (0 warn, 0 err)** | API, MockBillers, Tests |
| `dotnet build gui/PayLink.Gui -c Release` | **PASS (0 warn, 0 err)** | Host & reverse proxy |
| `node --check gui/.../*.js` | **PASS (16/16 files)** | Syntax only; not browser-E2E |
| `dotnet test PayLink.slnx -c Release` | **250 Passed, 0 Failed, 74 Skipped** (324 total, 8 s) | 71 DB/API + 3 RabbitMQ skipped |
| `scripts/check-coverage.py --threshold 70` | **PASS — 86.3% (227/263 lines)** | Domain-logic scope (NFR-6, D-22) |
| Overall Cobertura XML | **26.0% line (973/3,741), 18.4% branch** | `PayLink.Api` 24.3%, `MockBillers` 70.0% |
| `dotnet format PayLink.slnx --verify-no-changes` | **FAIL (whitespace)** | `FraudDataReader.cs(32–33)` |

### 6.2 Exact Domain-Logic Coverage Breakdown (`scripts/check-coverage.py`)

| File | Covered | Total Lines | Line % |
|---|---:|---:|---:|
| `Payments/PaymentState.cs` | 64 | 65 | 98.5% |
| `Payments/Payment.cs` | 20 | 22 | 90.9% |
| `Payments/PaymentStatus.cs` | 0 | 24 | 0.0% |
| `Payments/InvalidTransitionException.cs` | 3 | 3 | 100.0% |
| `Fees/FeeCalculator.cs` | 16 | 18 | 88.9% |
| `Fraud/FraudChain.cs` | 22 | 22 | 100.0% |
| `Wallets/MoneyAmount.cs` | 2 | 2 | 100.0% |
| `Catalog/CatalogValidator.cs` | 38 | 42 | 90.5% |
| `Reconciliation/ReconciliationRules.cs` | 9 | 9 | 100.0% |
| `Reconciliation/SettlementCsv.cs` | 36 | 39 | 92.3% |
| `Billers/ElectroCoMoney.cs` | 13 | 13 | 100.0% |
| `Billers/ElectroCoRequestSigner.cs` | 4 | 4 | 100.0% |
| **DOMAIN LOGIC TOTAL (threshold 70%)** | **227** | **263** | **86.3% ✅** |

*Note on `PaymentStatus.cs` (0/24):* Contains enum/metadata lines not executed in the pure unit-test subset; even including those 24 uncovered lines, domain-logic coverage comfortably exceeds the 70% threshold.

### 6.3 Hard Cases (Brief §2.7) — Automated Test Inventory

1. `HardCase1_SameRequestTwice_OnePaymentOneCharge` (`PaymentApiTests`) — **skipped without DB**
2. `HardCase2_SlowBiller_PaymentIsUnknown_AndMoneyStaysHeld` (`PaymentApiTests`) — **skipped without DB**
3. `HardCase3_AquaCoRefuses_HoldIsReleased` (`PaymentApiTests`) — **skipped without DB** *(note: asserts hold release/reason, not SMS)*
4. `HardCase4_TwoSimultaneousPayments_BalanceCoversOne` (`PaymentApiTests`) — **skipped without DB**
5. `HardCase5_ProvidersDown_PaymentCompletes_ThenUndeliveredAfterThreeRetries` (`ReliabilityTests`) — **skipped without DB**
6. `HardCase6_DuplicateSuccessCallback_CompletesOnce` (`PaymentApiTests`) — **skipped without DB**
7. `HardCase7_*` (2 tests, `ReconciliationApiTests`) — **skipped without DB**
8. `HardCase8_NewBiller_IsPaidEndToEnd_WithOnlyAnAdapterAndConfiguration` (`NewBillerTests`) — **skipped without DB** (unit factory tests passed)

---

## 7. CI/CD Pipeline, Deployment, Health Checks & Rollback

Full operational guide: `docs/deployment.md`.

### Pipeline (`.github/workflows/dotnet.yml`)
1. **`build-and-test` (`ubuntu-latest`):** real `postgres:17` + `rabbitmq:4.1-management` services → `restore` → `dotnet format --verify-no-changes` → `build -c Release` → `migrations/run.sh` → `dotnet test` (`PAYLINK_REQUIRE_INTEGRATION=true`) → `assert-no-skipped-tests.py` → `reportgenerator` → `check-coverage.py --threshold 70` → upload `coverage-report` artifact → `docker compose config --quiet` → build SHA-tagged Docker images.
2. **`smoke-test` (`ubuntu-latest`):** `docker compose up -d --build` → poll `GET /health` → execute `bash scripts/smoke.sh` (register, login, 401 checks, top-up, inquiry, D-16 mismatch, pay, idempotency, insufficient funds, AquaCo `000` refusal/refund, logout) → teardown (`down -v`).
3. **`deploy` (`self-hosted`, `push` to `main` only):** runs `./scripts/deploy.sh` with `IMAGE_TAG=<github.sha>` and GitHub Actions secrets.

### Health Checks & Rollback Limitations
- **Health checks:** API `GET /health` runs `SELECT 1` on PostgreSQL (`200 healthy` / `503 unhealthy`); `postgres` runs `pg_isready`; `rabbitmq` runs `rabbitmq-diagnostics -q check_port_connectivity`; `mock-billers` has **no Docker healthcheck**.
- **Rollback:** Images are tagged `paylink-api:<IMAGE_TAG>`, so `deploy.sh` restarts the previous tagged image (`--no-build --no-deps api`) if deployment or `/health` fails, then exits `1`.
- **Key limitations:** (1) First deploy has no previous image; (2) Same-SHA re-run cannot roll back; (3) `docker image prune -a` removes rollback targets; (4) API-only rollback (`--no-deps`), not `mock-billers` or config; (5) Forward-only additive migrations (no `down` scripts); (6) Shallow `/health` (doesn't check RabbitMQ, billers, or workers); (7) GUI not containerized; (8) No container registry; (9) Brief restart downtime; (10) No alerting/log aggregation.

### Local Self-Hosted vs. Cloud Deployment Comparison

| Dimension | Local Self-Hosted Compose (Current) | Managed Cloud / Kubernetes |
|---|---|---|
| Cost | \$0 hosting | Monthly compute, DB, broker, TLS |
| Availability | Single laptop; SPOF | Multi-AZ HA, auto-restart/failover |
| Scaling | Vertical, single node | Horizontal autoscaling + clustered broker |
| Security & Secrets | GitHub Secrets → local bash; HTTP only; private repo required | Secret manager, OIDC, managed TLS, private VPC |
| Rollback | `paylink-api:<sha>` restart, brief downtime | Blue/green or canary + DB PITR |
| Observability | `/health` + `docker compose logs` | Probes, metrics, traces, centralized logs, alerts |

---

## 8. AI Use, Honest Limitations & Remaining Manual Work

### Summary of AI Interactions & Corrections (`docs/prompt-log.md`)
- **Phase 1:** Requirements pack (`FR-1`–`FR-28`), PlantUML diagram creation & simplification, QA checklist. Note: two correction examples in the Phase 1 log are explicitly labelled *illustrative reconstructions*, not verified historical transcripts.
- **Phase 2 (11–17 Dec):** Architecture gap analysis, ADR-001 to ADR-003 drafting, Accounts & Wallet slice, payment state machine + migration `002` + catalog (rejected `SentToBiller` self-transition; replaced direct `audit_logs` insert with `AuditWriter`; fixed disabled-service `LEFT JOIN` bug; disabled `NetCo`), Phase One payment flow (fixed nested DB connection pool starvation risk).
- **18 Dec Submission Pass:** Verified real unit tests and 86.3% domain coverage; caught `dotnet format` failure in `FraudDataReader.cs`; annotated stale `IMPLEMENTATION_STATUS.md` and `gui/README.md`; updated `README.md`, `ADR-003` (migrations `006`–`008`), `deployment.md`, `design-patterns.md`, and `demo-script.md`; **kept `ADR-004` as `Proposed`**.

### Key Remaining Risks & Manual Actions
1. Run `dotnet format PayLink.slnx` to fix whitespace in `src/PayLink.Api/Fraud/FraudDataReader.cs` (lines 32–33).
2. Run `./scripts/test-local.sh` with Docker running to verify all 324 tests pass (0 skipped) against real PostgreSQL 17 and RabbitMQ 4.1.
3. Push to GitHub `main` and capture real green screenshots/URLs for `build-and-test`, `smoke-test`, and `deploy` (configure GitHub Secrets first).
4. Record the 8-minute demo video using `docs/demo-script.md` (**no video file exists yet**).
5. Have the team formally sign off on **ADR-004** (and complete team member names/roles in Section 1).
6. Run the **NFR-2 load test** (100 payments/s for 60 s) against mock billers and attach results.
7. Optionally confirm instructor policy on reconstructed Phase 1 prompt-log corrections and patch-series TDD evidence.
