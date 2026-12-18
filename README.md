# PayLink

Bill-payment and digital wallet backend (**ASP.NET Core 9**, **PostgreSQL 17**, **RabbitMQ 4.1**, **Docker Compose**, and a lightweight **Web GUI**). Customers pay electricity, water, and mobile top-ups from an EGP wallet where every money movement is an append-only ledger entry.

---

## Quick Start (Recommended — Docker Compose)

Prerequisites: **Docker Desktop** (or Docker Engine with Compose v2), **Git**, and optionally **.NET 9 SDK** (only needed to run the Web GUI or tests locally).

### 1. Create `.env` from `.env.example`

**Linux / macOS / Git Bash:**
```bash
cp .env.example .env
# Generate a JWT signing secret (at least 32 bytes) and paste it into PAYLINK_JWT_SECRET:
openssl rand -base64 48
```

**Windows PowerShell:**
```powershell
Copy-Item .env.example .env
# Generate a 48-byte random JWT secret:
$bytes = New-Object byte[] 48
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
[Convert]::ToBase64String($bytes)
# Paste that output as PAYLINK_JWT_SECRET=... inside .env
```

> **Important:** The API refuses to start in Docker without `PAYLINK_JWT_SECRET` (at least 32 bytes). Set `PAYLINK_ADMIN_EMAIL` and `PAYLINK_ADMIN_PASSWORD` as well if you want a bootstrap administrator created on first start (10+ characters with letters and digits; password must be changed at first login).

### 2. Start the stack

```bash
docker compose up --build
```

Compose starts PostgreSQL (`5432`), applies `migrations/001`–`008` once via the `migrate` service, starts RabbitMQ (`5672`, management UI `15672`), starts Mock Billers (`5200`), and starts the PayLink API (`5100`).

### 3. Verify it is healthy

```bash
curl http://localhost:5100/
# {"message":"PayLink API is running"}

curl http://localhost:5100/health
# {"status":"healthy"}
```

### 4. Start the Web GUI (optional, separate terminal)

```bash
dotnet run --project gui/PayLink.Gui
```

Open **http://localhost:5300** (forwards `/api/*` to `http://localhost:5100`).

### Reset to a clean database

```bash
docker compose down -v
docker compose up --build
```

---

## Environment Variables (`.env.example`)

| Variable | Required? | Default in Compose | Purpose |
|---|---|---|---|
| `PAYLINK_JWT_SECRET` | **Yes** | *(none — fails if empty)* | HS256 JWT signing key (≥ 32 bytes) |
| `POSTGRES_PASSWORD` | Local default | `change-me-local-only` | PostgreSQL `paylink_user` password (must match initial volume creation) |
| `RABBITMQ_PASSWORD` | Local default | `change-me-local-only` | RabbitMQ `paylink` user password |
| `ELECTROCO_SIGNING_SECRET` | Local default | `change-me-local-only` | Shared HMAC-SHA256 secret for ElectroCo v2 API and mock |
| `TOPUPNET_CALLBACK_TOKEN` | Local default | `local-callback-token` | Shared `X-Callback-Token` for TopUpNet async callbacks |
| `PAYLINK_ADMIN_EMAIL` | Optional | *(empty)* | Bootstrap admin email (used only while no active admin exists) |
| `PAYLINK_ADMIN_PASSWORD` | Optional | *(empty)* | Bootstrap admin password (10+ chars, letters + digits) |

Never commit `.env` or real credentials.

---

## Alternative: Run API & Mock Billers with `dotnet run`

Do **not** run this at the same time as the Compose `api` container (both use port `5100`).

**PowerShell one-command helper:**
```powershell
.\run-local.ps1
```
This starts PostgreSQL + RabbitMQ + migrations in Docker, then launches Mock Billers (`5200`), GUI (`5300`), and API (`5100`) using `dotnet run`. In Development mode, `src/PayLink.Api/appsettings.Development.json` provides the local DB connection string, `ElectroCo:SigningSecret`, and `TopUpNet:CallbackToken`, and `TokenService` creates a temporary per-process JWT secret if `PAYLINK_JWT_SECRET` is unset.

**Manual equivalent:**
```bash
docker compose stop api mock-billers
docker compose up -d --wait postgres rabbitmq
docker compose run --rm migrate
dotnet run --project src/PayLink.Api --launch-profile http
```

---

## Authentication and Roles

Every endpoint except `GET /`, `GET /health`, `GET /db-test`, `GET /openapi/v1.json`, `GET /api/billers[/{id}]`, `POST /api/auth/register`, `POST /api/auth/login`, and `POST /api/callbacks/topupnet` (shared `X-Callback-Token`) requires `Authorization: Bearer <token>`. The legacy `X-Actor-Id` header has been removed.

- Customers self-register with `POST /api/auth/register` as **BASIC** (`5,000 EGP/day`) and may request an upgrade to **VERIFIED** (`30,000 EGP/day`).
- The bootstrap admin (from `.env`) must change their password on first login, then creates `SUPPORT`, `ADMIN`, and `AGENT` accounts via `POST /api/admin/staff`.
- Login is rate-limited per IP (`Auth:RateLimitPerMinute`, default `20`) and locks for 15 minutes after 5 consecutive failures.
- Logout, account disable, and password change increment `token_version` and revoke earlier tokens.
- `audit_logs` and `ledger_entries` are append-only (enforced by PostgreSQL triggers in migration `006`).

| Role | Capabilities |
|---|---|
| `CUSTOMER` | Own profile, wallet, ledger, `SIMULATED_CARD` top-up, inquiry, pay, request Verified, request refund on `COMPLETED` payments |
| `AGENT` | Own wallet, `AGENT_CASH` top-ups for customers, pay on behalf of active customers (earns 40% fee commission) |
| `SUPPORT` | Payment lookup by reference, customer search, block/unblock accounts, reconciliation CSV uploads/reports, approve/decline refund requests |
| `ADMIN` | Staff management, customer verification approvals, biller/service CRUD, runtime fees/limits/promotions, daily stats, filterable audit logs |

---

## Implemented Endpoints

OpenAPI specification: **`GET /openapi/v1.json`**.

| Area | Endpoints |
|---|---|
| Health | `GET /`, `GET /health`, `GET /db-test` |
| Auth | `POST /api/auth/register`, `/login`, `/logout`, `/change-password`; `GET /api/auth/me` |
| Wallets | `GET /api/me/wallet`, `GET /api/wallets/{id}`, `GET /api/wallets/{id}/ledger`, `POST /api/wallets/{id}/top-ups` |
| Verification | `POST/GET /api/me/verification-requests`, `GET /api/admin/verification-requests`, `POST .../{id}/approve` & `/reject`, `PUT /api/admin/customers/{id}/verification` |
| Staff & Customers | `GET/POST /api/admin/staff`, `PUT /api/admin/staff/{id}`, `GET /api/admin/customers[?search=]`, `GET /api/admin/customers/{id}` |
| Catalog (public) | `GET /api/billers`, `GET /api/billers/{id}` |
| Catalog (admin) | `GET/POST /api/admin/billers`, `PUT /api/admin/billers/{id}`, `POST .../{id}/enable` & `/disable`, `POST /api/admin/billers/{id}/services`, `PUT /api/admin/services/{id}`, `POST .../{id}/enable` & `/disable` |
| Payments | `POST /api/bills/inquiry`, `POST /api/payments` (`Idempotency-Key` header), `GET /api/payments/{id}`, `POST /api/callbacks/topupnet` |
| Agent (FR-17) | `GET /api/agent/customers[?search=]`, `POST /api/agent/payments` (`Idempotency-Key`), `GET /api/agent/payments` |
| Refunds (FR-27) | `POST /api/payments/{id}/refund-requests`, `GET /api/me/refund-requests`, `GET /api/support/refund-requests`, `POST .../{id}/approve` & `/reject` |
| Support | `GET /api/support/payments/{reference}`, `POST /api/support/accounts/{userId}/block` & `/unblock` |
| Reconciliation | `POST /api/support/reconciliation/runs?billerCode=&businessDate=` (`text/csv`), `GET /api/support/reconciliation/runs/{id}` |
| Admin Config (FR-24) | `GET /api/admin/config`, `PUT /api/admin/config/limits`, `PUT /api/admin/config/fees/{serviceId}`, `POST/PUT/DELETE /api/admin/config/promotions[/{id}]` |
| Reporting & Audit | `GET /api/admin/stats/daily[?date=yyyy-MM-dd]` (FR-28), `GET /api/admin/audit-logs` (FR-25) |

### Simulating Mock Biller Failures

- Account / meter / phone ending in **`000`** → refused immediately (`Failed → Refunded`, hold released).
- Account / meter / phone ending in **`999`** → sleeps 12 s (exceeds 10 s timeout → `Unknown`, money stays held until re-query or reconciliation).
- SMS outage simulation: `curl -X POST http://localhost:5200/notifications/sms/down` (restore with `/up`); inspect delivered messages at `GET http://localhost:5200/notifications/sent`.

---

## Testing & Smoke Verification

### Full CI-equivalent test suite (Linux / macOS / Git Bash)

```bash
./scripts/test-local.sh
```

### Manual test run (bash)

```bash
docker compose up -d --wait postgres rabbitmq
docker compose run --rm migrate
docker compose stop api
export PAYLINK_TEST_DB="Host=localhost;Port=5432;Database=paylink;Username=paylink_user;Password=change-me-local-only"
export PAYLINK_TEST_RABBITMQ=localhost PAYLINK_TEST_RABBITMQ_USER=paylink PAYLINK_TEST_RABBITMQ_PASSWORD=change-me-local-only
dotnet test PayLink.slnx --configuration Release
```

### Manual test run (Windows PowerShell)

```powershell
docker compose up -d --wait postgres rabbitmq
docker compose run --rm migrate
docker compose stop api
$env:PAYLINK_TEST_DB="Host=localhost;Port=5432;Database=paylink;Username=paylink_user;Password=change-me-local-only"
$env:PAYLINK_TEST_RABBITMQ="localhost"
$env:PAYLINK_TEST_RABBITMQ_USER="paylink"
$env:PAYLINK_TEST_RABBITMQ_PASSWORD="change-me-local-only"
dotnet test PayLink.slnx --configuration Release
```

Without `PAYLINK_TEST_DB` / `PAYLINK_TEST_RABBITMQ`, database and RabbitMQ integration tests are **skipped** while pure unit tests still run. In CI, `PAYLINK_REQUIRE_INTEGRATION=true` makes missing services fail loudly.

### End-to-end smoke test (against running Compose stack)

```bash
bash scripts/smoke.sh
```

---

## Messaging, Reconciliation, and ElectroCo v2

- **RabbitMQ & Transactional Outbox:** Payment completion/failure and settlement uploads commit business rows + `outbox_messages` together, published to durable topic exchange `paylink.events`. Failed messages retry via `<queue>.retry` (10 s TTL) and land in `<queue>.dead` after `RabbitMq:MaxDeliveryAttempts` (default 10). Re-queue a dead-lettered message after fixing the cause:
  ```sql
  UPDATE outbox_messages SET published_at = NULL WHERE id = '<message id>';
  ```
  Without `RabbitMq__Host`, polling workers handle notifications and reconciliation automatically. See [ADR-004](docs/adr/ADR-004-rabbitmq-messaging.md).
- **Reconciliation CSV:** Header `reference,amount,status` (bill amount without fee; `SETTLED` or `FAILED`; max 1,000,000 bytes / 10,000 rows). Upload returns `202` with run ID; duplicate content for the same biller returns `409`.
- **ElectroCo API v2:** Uses renamed snake_case fields, integer piasters, and `HMAC-SHA256` request signing (`ELECTROCO_SIGNING_SECRET`). Details: [docs/electroco-v2.md](docs/electroco-v2.md).

---

## Documentation Index

- **Final Report:** [docs/final-report.pdf](docs/final-report.pdf) | [docs/final-report.md](docs/final-report.md)
- **Demo Script (8 min, script only — no video included):** [docs/demo-script.md](docs/demo-script.md)
- **Design Patterns (5 patterns):** [docs/design-patterns.md](docs/design-patterns.md)
- **ADRs (ADR-001 to ADR-004):** [docs/adr/README.md](docs/adr/README.md)
- **Deployment, Health Checks & Cloud Comparison:** [docs/deployment.md](docs/deployment.md)
- **AI Prompt Log:** [docs/prompt-log.md](docs/prompt-log.md)
- **Requirements & UML:** [docs/requirements.md](docs/requirements.md) | [docs/design/README.md](docs/design/README.md)
- **ElectroCo v2 Contract:** [docs/electroco-v2.md](docs/electroco-v2.md)
- **GUI Guide:** [gui/README.md](gui/README.md)
- **Verification Records:** [docs/testing/VERIFICATION_2026-12-18.md](docs/testing/VERIFICATION_2026-12-18.md) | [docs/testing/TDD_EVIDENCE.md](docs/testing/TDD_EVIDENCE.md)
