# Implementation status: authentication pass (18 Dec 2026 — HISTORICAL SNAPSHOT)

> **Note:** This file records an **earlier** pass (before FR-27 refunds, FR-24 runtime config, FR-28 daily stats, FR-25 audit log viewer, FR-17 agent payments, and ElectroCo API v2 were added). See [`docs/final-report.md`](final-report.md) and [`README.md`](../README.md) for the current implementation status.

This file records what was changed in this pass and, just as important, what was and was not verified.
It replaces no earlier document; `PHASE2_GAP_ANALYSIS.md` and `EMERGENCY_COMPLETION_PLAN.md` describe older states.

## Verification environment (honest limits)
The sandbox used for this work had **no NuGet access and no Docker**, so `dotnet build`, `dotnet test` and `docker compose` were **never run on this code**. What was actually done:

| Check | Result |
|---|---|
| Migrations 001-006 on a fresh PostgreSQL 16, then re-run | applied cleanly; re-run skips all; 23 tables |
| Auth SQL (unique email, lockout update, append-only triggers, one pending verification, search, last-admin query) executed in psql | behaved as designed |
| `PasswordHasher` + `TokenService` executed in a console harness (.NET 8) | 23/23 checks passed |
| API sources compiled (net8 + type-only stubs for Npgsql, RabbitMQ, OpenAPI) | no errors in new or changed files |
| Test sources (TestApp, AuthApiTests, Security tests) compiled against xunit/WebApplicationFactory stubs | no errors |
| GUI JavaScript | all files pass `node --check`; not run in a browser |
| **xUnit suite, integration tests, coverage, Docker, CI run, performance test** | **NOT RUN** |

Run `dotnet test PayLink.slnx` (README, "Develop and test") before trusting any of it.

## Changed
* **Real authentication** replaces the `X-Actor-Id` header: email/password, PBKDF2-SHA256 (210k iterations), HS256 JWT (no extra package), per-request check of status/role/token version, lockout (5 failures, 15 min), per-IP rate limit, logout/disable/password-change revoke tokens.
* **Roles** ADMIN / SUPPORT / CUSTOMER / AGENT enforced on every endpoint; the role is read from the database.
* **Previously open endpoints secured**: wallet read, ledger, **top-ups (anyone could credit any wallet)**, account creation (removed), bill inquiry.
* **Staff management**: admin creates ADMIN/SUPPORT/AGENT, temporary password shown once and must be changed at first login, last-active-admin protection, all audited.
* **Bootstrap admin** from `PAYLINK_ADMIN_EMAIL` / `PAYLINK_ADMIN_PASSWORD`; seeded accounts `...a1`/`...a2` are disabled and have no credentials.
* **Verification** workflow (request, admin approve/reject, direct admin change), audited; limits come from the stored level.
* **Append-only** `audit_logs` and `ledger_entries` enforced by database triggers.
* `/health` endpoint added; compose, `.env.example`, deploy script and README updated; workflow gained an image-build step and a self-hosted `deploy` job.
* GUI: email/password sign-in, registration, forced password change, admin Staff and Customers screens, Agent desk, token in `sessionStorage`.
* Tests: existing tests migrated to the new auth; 20 API/database tests and 10 unit tests added (daily limit Basic vs Verified was previously untested).

## Not done (do not treat as complete)
* **Refund workflow (FR-27)**: not implemented (tables exist, no endpoints).
* **Admin fee/limit editing (FR-24)** and **dashboard statistics (FR-28)**: no endpoints.
* **Audit-log viewing endpoint** for admins; **support views of reconciliation differences for ADMIN** (endpoints are SUPPORT only).
* **Agent pays on behalf of a customer and earns commission (FR-17)**: payment flow has no agent path; only agent cash top-ups exist.
* Support dashboard customer search UI is not wired to `/api/admin/customers`.
* **Concurrent last-admin race** and **login lockout concurrency** have no automated test.
* NetCo (optional), performance test (100 payments/s), coverage evidence, requirements/ADR/pattern/report/prompt-log updates, demo script: not done in this pass. The prompt log must be written by the team from real interactions.
* `dotnet format --verify-no-changes` in CI may flag new files; run `dotnet format PayLink.slnx` once.
* Rate limiting keys on the connection IP; behind the GUI proxy all browsers share the proxy IP, so raise `Auth:RateLimitPerMinute` or forward the client IP before public use.
