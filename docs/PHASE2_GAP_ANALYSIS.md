# PayLink Phase 2 Gap Analysis

**Review date:** 11 December 2026  
**Scope:** Static review of the supplied Phase 1 repository and the student brief. No source code was changed during this review.

## 1. Repository snapshot

| Area | Found in repository | Review result |
|---|---|---|
| Solution | `PayLink.slnx` | Contains one API project and one API test project. |
| Backend | `src/PayLink.Api` | ASP.NET Core / .NET 10 minimal API. |
| Persistence dependency | `Npgsql` | PostgreSQL driver is referenced; no persistence/domain implementation or migrations were found. |
| API | `Program.cs` | Only `/` and `/db-test` endpoints are implemented. OpenAPI services/documentation are not configured in `Program.cs`. |
| Tests | `tests/PayLink.Api.Tests` | One smoke test checks that `/` responds successfully. No domain or integration test suite for payment behavior exists yet. |
| Database design | `docs/design/er-diagram.puml` | Design contains 19 entities/tables, but this is a diagram only; no SQL migration/schema files were found. |
| Other design | `docs/design/*.puml` | Use case, class, sequence, state and ER diagrams are present. |
| Containers | `docker-compose.yml`, API Dockerfile | Compose defines PostgreSQL and API. No mock biller containers or message broker are defined. |
| CI | `.github/workflows/dotnet.yml` | Restore, format verification, build and test on pushes/PRs to `main`; no coverage report, image build, deployment, health check or rollback step. |
| Documentation | `docs/requirements.md`, `docs/design/README.md`, `docs/prompt-log.md` | Phase 1 requirements, design notes and prompt log are present. |

## 2. Existing implementation versus Phase 2 scope

### Already present
- .NET 10 API project and solution.
- PostgreSQL connection test endpoint.
- Dockerfile for the API and Compose definition for API + PostgreSQL.
- Basic GitHub Actions build/test workflow.
- Phase 1 requirements and PlantUML design pack.
- One API smoke test.

### Not implemented in the reviewed source tree
- Accounts, customer/agent management, wallets, top-ups, ledger and holds.
- Biller catalog and service management.
- Payment orchestration, state transitions, idempotency and refunds.
- Biller adapters and mock biller services (ElectroCo, AquaCo and TopUpNet).
- Fee calculation, promotions and agent commissions.
- Notification delivery/retries and reconciliation processing.
- Domain/application/infrastructure module boundaries and dependency registration.
- Database migrations and implemented schema.
- The eight required hard-case automated tests and TDD commit evidence.
- Five documented design-pattern implementations and critique records.
- Three ADRs, event-driven evolution, broker/event bus and corresponding Compose services.
- ElectroCo v2 change request implementation.
- OpenAPI endpoint documentation and the required REST endpoint set.
- CI coverage reporting, container image build, local deployment, health check and rollback.

## 3. Important risks and decisions to resolve

1. **Money safety:** implement wallet balance changes as atomic ledger operations; do not use floating-point types. Enforce non-negative available balance under concurrent requests.
2. **Idempotency:** persist a unique `(requester_id, idempotency_key)` and return the original payment result for a repeated request. Detect reuse of a key with a different request payload.
3. **Timeout semantics:** an ElectroCo timeout at 12 seconds must lead to `Unknown`, not an automatic refund; the hold remains in place until later confirmation/refusal.
4. **Payment state machine:** enforce only transitions in `docs/design/payment-state.puml`. In particular, `Unknown` can later become `Completed` or `Failed`.
5. **Integration isolation:** protocol-specific formats, signing, piaster conversion and API versioning belong inside the relevant biller adapter. ElectroCo v2 must not require changes to payment or wallet modules.
6. **Schema drift:** the ER diagram has 19 entities but there are no migrations. Review constraints and indexes against actual workflows before generating migrations.
7. **Existing local changes:** the extracted Git working tree reports modifications to several tracked Phase 1 files. They are not part of today's documentation-only work and must be reviewed by the team before commit; do not reset them.
8. **Secrets:** `.env` exists in the archive. Do not commit or copy its values into documentation; verify that real credentials are excluded from Git and rotate them if they were committed.

## 4. Recommended implementation order after the 12 December midterm

1. Accounts/Wallet/Ledger and database migrations.
2. Payment domain/state machine, idempotency and atomic holds/releases.
3. Biller catalog, adapter interface and the three required mock billers.
4. Fees/commissions and fraud checks where required by the approved requirements.
5. Notifications and reconciliation, then event-driven evolution using a broker/event bus.
6. Eight hard-case tests, TDD evidence, coverage and performance verification.
7. ElectroCo v2 isolation test, OpenAPI, CI/CD, deployment and final report/demo.

## 5. Verification status

The .NET SDK is not installed in the environment used for this review (`dotnet: command not found`). Therefore `dotnet restore`, `dotnet build`, `dotnet test`, Docker Compose startup and live database connectivity were **not executed**. No passing result is claimed. Run these checks on a machine with .NET 10 and Docker installed before merging this review.
