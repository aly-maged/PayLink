# PayLink Emergency Completion Plan (written 17 Dec 2026, deadline 18 Dec)

## Gap analysis (state found in the repository, before Phase One)

| Requirement | Status | Note |
|---|---|---|
| FR-1, FR-3, FR-4, FR-5 accounts, wallet, ledger | Implemented, not verified at review | No authentication |
| FR-6, FR-7 biller catalog | Implemented, not verified at review | Has integration tests |
| FR-11 state machine | Implemented, not connected | Domain only, unit tested |
| FR-8, FR-9, FR-10, FR-12, FR-18, FR-20 | Not implemented | Tables exist (migration 002) |
| FR-13, FR-14, FR-15, FR-16 (timeout, callback, 3 billers, fees) | Not implemented | No adapters, no mocks |
| FR-19, FR-21 (Should) | Not implemented | |
| FR-22, FR-23 notifications | Not implemented | FR-22 is Must |
| FR-25 audit | Partial | Catalog and top-up only |
| FR-2, FR-17, FR-24, FR-26 (Should), FR-27, FR-28 (Could) | Not implemented | |
| Hard cases 1-8 | None tested | |
| 5 patterns | 1 of 5 (State) | |
| OpenAPI, 20+ endpoints | Partial | 14 `/api` endpoints, no OpenAPI |
| Docker | Partial | No mock billers |
| CI/CD | Partial | No image build, deploy, health check, rollback |
| Event-driven evolution, ElectroCo v2, report, video | Not implemented | |

## Status
Phase 1 implemented on 17 Dec (see `testing/PHASE_ONE_VERIFICATION.md`). The gap table above describes the state before it.

## Phases (ordered by marks at risk)

| # | Objective | Files | Tasks | Tests | Done when | Effort | Needs |
|---|---|---|---|---|---|---|---|
| 1 | Money-safe payment flow | `Payments/`, `Fees/`, `Fraud/`, `Billers/`, `mocks/`, migration 003 | inquiry, pay, idempotency, hold/capture/release, fees, limits, 3 adapters, callback, mocks | unit + API; hard cases 1,2,3,4,6 | tests green on real PostgreSQL | 3 h | wallet, catalog |
| 2 | Notifications and reliability | `Notifications/`, `Payments/` workers | SMS+push, 3 retries, re-query 1/5/15 min, recovery of stuck SENT_TO_BILLER | hard case 5 | provider down, payment still completes | 2.5 h | 1 |
| 3 | Reconciliation, event-driven, ADR | `Reconciliation/`, compose (broker), `docs/adr/` | settlement file report; outbox + RabbitMQ for notifications and reconciliation | hard case 7 | both run via broker in compose | 3 h | 2 |
| 4 | ElectroCo v2 | `Billers/ElectroCo*`, mock | signed requests, piasters, new field names | adapter tests | diff touches only integration + config | 1 h | 1 |
| 5 | CI/CD | `.github/workflows/` | image build, deploy on main, health check, rollback | pipeline run | green run on main | 1.5 h | 1 (start early: needs a runner) |
| 6 | Submission | `docs/` | report (15 p. max), pattern critiques, deployment comparison, quality analysis, prompt log, video, `final` tag | full run from clean clone | PDF uploaded | 4 h | all |

Phase 6 is worth marks and cannot be done by code generation alone: reserve its time first.
Phase 1 also covers hard case 8 by design (new adapter + one registration + configuration).

**Cut if time runs out, in this order:** FR-28, FR-27, FR-17 commission, FR-2, FR-24, performance run.
Do not cut: notifications, event-driven evolution, ElectroCo v2, CI/CD, report, video.
