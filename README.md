# PayLink

Bill-payment and wallet backend (ASP.NET Core 9, PostgreSQL 17). Customers pay electricity, water, mobile and internet bills from a wallet; every money movement is a ledger entry.

## Run it

Create `.env` from `.env.example` and set `PAYLINK_JWT_SECRET` (the API container refuses to start without a signing secret of at least 32 bytes):

```bash
git clone <repository-url> PayLink && cd PayLink
cp .env.example .env
# set PAYLINK_JWT_SECRET (e.g. openssl rand -base64 48) in .env
docker compose up --build
```

PowerShell equivalent before `docker compose up --build`:

```powershell
Copy-Item .env.example .env
# Set PAYLINK_JWT_SECRET in .env (for example 48 random bytes)
docker compose up --build
```

Compose starts RabbitMQ (management UI http://localhost:15672, user `paylink`, password `RABBITMQ_PASSWORD`), PostgreSQL, applies every file in `migrations/` once (the `migrate` service), then starts the API and the mock billers (port 5200).

- API: http://localhost:5100 (`GET /` should answer `PayLink API is running`, `GET /health` checks database readiness)
- Web GUI: run `dotnet run --project gui/PayLink.Gui` to open http://localhost:5300 (proxies `/api/*` to the API)
- Database: `localhost:5432`, database `paylink`, user `paylink_user`
- The default database/broker passwords are local-development values in `.env.example`. Edit `.env` before `docker compose up` to change them.
- Start over with an empty database: `docker compose down -v`

## Run the API with `dotnet run` (without the api container)

The API needs PostgreSQL on `localhost:5432`. If it is not running you will see `Failed to connect to 127.0.0.1:5432 ... Connection refused`. Start the database first:

```powershell
.\run-local.ps1          # Postgres + migrations in Docker, mock billers and the API with dotnet
```

or by hand: `docker compose up -d --wait postgres migrate`, then `dotnet run --project src/PayLink.Api --launch-profile http`. Do not run this together with `docker compose up` (the compose `api` container uses the same port 5100). The Development connection string is in `src/PayLink.Api/appsettings.Development.json`.

## Authentication and roles

Every endpoint except `GET /api/billers`, `POST /api/auth/register`, `POST /api/auth/login` and the TopUpNet callback (which has its own shared token) needs `Authorization: Bearer <token>`. The `X-Actor-Id` header used earlier no longer exists.

First-time setup (the API refuses to start without a JWT secret and creates no default accounts):

```bash
cp .env.example .env
# edit .env: set PAYLINK_JWT_SECRET (openssl rand -base64 48), PAYLINK_ADMIN_EMAIL and PAYLINK_ADMIN_PASSWORD
docker compose up --build
```

The bootstrap administrator is created once, only while no active administrator exists, and must change the password at first sign-in. After that the admin creates `SUPPORT`, `ADMIN` and `AGENT` accounts with `POST /api/admin/staff` (a temporary password is returned once if none is supplied). Customers register themselves with `POST /api/auth/register` and start as **Basic** (5,000 EGP/day); an admin approves an upgrade to **Verified** (30,000 EGP/day).

| Role | Can do |
|---|---|
| Customer | own profile, wallet, ledger, top-up (simulated card), inquiry, pay, request Verified |
| Agent | own wallet, cash top-ups for customers |
| Support | payment lookup, customer search, block/unblock, reconciliation |
| Admin | everything administrative: staff, customers and verification, billers and services |

Login is rate limited per IP (`Auth:RateLimitPerMinute`, default 20) and an account locks for 15 minutes after 5 consecutive failures. Logging out, disabling an account or changing a password revokes earlier tokens. Audit and ledger rows are append-only (enforced by database triggers).

## Endpoints

| Area | Endpoints |
|---|---|
| Authentication | `POST /api/auth/register`, `/login`, `/logout`, `/change-password`; `GET /api/auth/me` |
| Wallet | `GET /api/me/wallet`, `GET /api/wallets/{id}` and `/ledger` (owner, support or admin), `POST /api/wallets/{id}/top-ups` |
| Customer self-service | `POST/GET /api/me/verification-requests` |
| Staff (admin) | `GET/POST /api/admin/staff`, `PUT /api/admin/staff/{id}` |
| Customers (admin, support read) | `GET /api/admin/customers[?search=]`, `GET /api/admin/customers/{id}`, `PUT /api/admin/customers/{id}/verification`, `GET /api/admin/verification-requests`, `POST .../{id}/approve` and `/reject` |
| Biller catalog (customer) | `GET /api/billers`, `GET /api/billers/{id}` |
| Biller catalog (admin) | `GET/POST /api/admin/billers`, `PUT /api/admin/billers/{id}`, `POST /api/admin/billers/{id}/disable` and `/enable`, `POST /api/admin/billers/{id}/services`, `PUT /api/admin/services/{id}`, `POST /api/admin/services/{id}/disable` and `/enable` |
| Payments | `POST /api/bills/inquiry`, `POST /api/payments` (header `Idempotency-Key`), `GET /api/payments/{id}`, `POST /api/callbacks/topupnet` |
| Support | `GET /api/support/payments/{reference}`, `POST /api/support/accounts/{userId}/block` and `/unblock` |
| Reconciliation (support) | `POST /api/support/reconciliation/runs?billerCode=&businessDate=`, `GET /api/support/reconciliation/runs/{id}` |

OpenAPI document: `GET /openapi/v1.json`.

To make a mock biller fail on purpose, use a meter, account or phone number ending in `000` (refused) or `999` (slower than the 10 s timeout).

## Develop and test

```bash
docker compose up -d --wait postgres migrate rabbitmq   # database with the schema, and the broker
docker compose stop api                                 # a running API would take the tests' messages
export PAYLINK_TEST_DB="Host=localhost;Port=5432;Database=paylink;Username=paylink_user;Password=change-me-local-only"
export PAYLINK_TEST_RABBITMQ=localhost PAYLINK_TEST_RABBITMQ_USER=paylink PAYLINK_TEST_RABBITMQ_PASSWORD=change-me-local-only
dotnet test PayLink.slnx
```

Without `PAYLINK_TEST_DB` the tests that need a database are reported as skipped, and without `PAYLINK_TEST_RABBITMQ` the broker tests are too; unit tests still run. CI sets it, applies migrations with `migrations/run.sh`, and publishes a coverage report on every push.

Migrations are plain SQL named `NNN_description.sql`. `migrations/run.sh` applies each file once and records it in `schema_migrations`, so it is safe to run repeatedly.

## Documentation

`docs/requirements.md`, `docs/design/` (PlantUML), `docs/adr/` (architecture decisions), `docs/prompt-log.md`.

## Notifications and recovery

SMS and push are queued when a payment completes or fails, released by the RabbitMQ event and then sent: one attempt plus 3 retries (30 s apart), then `UNDELIVERED`. The status is shown in `GET /api/support/payments/{reference}`.

A second worker moves payments left in `SENT_TO_BILLER` for 120 s to `UNKNOWN`, and re-queries `UNKNOWN` payments 1, 5 and 15 minutes later. Silence never causes a refund.

To simulate an SMS outage: `curl -X POST localhost:5200/notifications/sms/down` (and `/up`). Sent messages: `GET localhost:5200/notifications/sent`.

Settings: `Recovery:StuckAfterSeconds`, `Recovery:RetryAfterSeconds`, `Notifications:RetryDelaySeconds`, `Workers:PollSeconds`.

## Reconciliation

The request body is the CSV file. Header `reference,amount,status`; the amount is the bill amount without the PayLink fee; status is `SETTLED` or `FAILED`. At most 1,000,000 bytes and 10,000 records.

```bash
# SUPPORT_TOKEN: accessToken from POST /api/auth/login for a Support account
printf 'reference,amount,status\nPL-<reference of a payment>,100.00,SETTLED\n' > settlement.csv
curl -i -X POST "localhost:5100/api/support/reconciliation/runs?billerCode=ELECTROCO&businessDate=$(date +%F)" \
  -H "Authorization: Bearer $SUPPORT_TOKEN" -H "Content-Type: text/csv" --data-binary @settlement.csv
curl "localhost:5100/api/support/reconciliation/runs/<id>" -H "Authorization: Bearer $SUPPORT_TOKEN"
```

Submission answers `202` with the run id; the report is `PENDING` until the consumer finishes. The same content for the same biller answers `409`. Difference types: `SETTLED_BUT_FAILED`, `STATUS_MISMATCH`, `AMOUNT_MISMATCH`, `UNKNOWN_TO_PAYLINK` (not a payment of this biller) and `MISSING_FROM_FILE` (completed on the business date, Cairo time, but not listed in this file). Reconciliation never changes a payment or moves money.

## Messaging

Events go through a PostgreSQL outbox to RabbitMQ; see [ADR-004](docs/adr/ADR-004-rabbitmq-messaging.md). A message that keeps failing lands in `paylink.notifications.dead` or `paylink.reconciliation.dead`. After fixing the cause, publish it again (its id is in the dead-lettered message):

```sql
UPDATE outbox_messages SET published_at = NULL WHERE id = '<message id>';
```

Without `RabbitMq__Host` (for example `dotnet run` alone) there is no broker: notifications and settlement files are processed by polling workers.

## ElectroCo API v2

ElectroCo is called through its v2 API: renamed fields, amounts in integer piasters, every request signed with HMAC-SHA256. Only the ElectroCo adapter and its mock know this; PayLink still uses decimal EGP. The API and the mock ElectroCo need the same secret: set `ELECTROCO_SIGNING_SECRET` in `.env` (see `.env.example`; Docker Compose passes it as `Billers__ElectroCo__SigningSecret` and `ElectroCo__SigningSecret`). Without it the API sends nothing to ElectroCo and treats each call as "no answer". Details, contract and assumptions: [docs/electroco-v2.md](docs/electroco-v2.md).
