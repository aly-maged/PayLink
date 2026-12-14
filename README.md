# PayLink

Bill-payment and wallet backend (ASP.NET Core 9, PostgreSQL 17). Customers pay electricity, water, mobile and internet bills from a wallet; every money movement is a ledger entry.

## Run it (two commands)

```bash
git clone <repository-url> PayLink && cd PayLink
docker compose up --build
```

Compose starts PostgreSQL, applies every file in `migrations/` once (the `migrate` service), then starts the API.

- API: http://localhost:5100 (`GET /` should answer `PayLink API is running`)
- Database: `localhost:5432`, database `paylink`, user `paylink_user`
- The default password is a local-development value. To change it, copy `.env.example` to `.env` and edit it before `docker compose up`.
- Start over with an empty database: `docker compose down -v`

## Endpoints

| Area | Endpoints |
|---|---|
| Accounts and wallet | `POST /api/accounts`, `GET /api/wallets/{id}`, `POST /api/wallets/{id}/top-ups`, `GET /api/wallets/{id}/ledger` |
| Biller catalog (customer) | `GET /api/billers`, `GET /api/billers/{id}` |
| Biller catalog (admin) | `GET/POST /api/admin/billers`, `PUT /api/admin/billers/{id}`, `POST /api/admin/billers/{id}/disable` and `/enable`, `POST /api/admin/billers/{id}/services`, `PUT /api/admin/services/{id}`, `POST /api/admin/services/{id}/disable` and `/enable` |

Admin endpoints need the header `X-Actor-Id: <id of a user with role ADMIN>`. Migration 002 seeds one admin, `00000000-0000-0000-0000-0000000000a1`, plus the billers ElectroCo, AquaCo, TopUpNet (active) and NetCo (disabled). This header is a development stand-in for authentication: do not expose the API publicly.

## Develop and test

```bash
docker compose up -d --wait postgres migrate      # database with the schema
export PAYLINK_TEST_DB="Host=localhost;Port=5432;Database=paylink;Username=paylink_user;Password=change-me-local-only"
dotnet test PayLink.slnx
```

Without `PAYLINK_TEST_DB` the tests that need a database are reported as skipped; unit tests still run. CI sets it, applies migrations with `migrations/run.sh`, and publishes a coverage report on every push.

Migrations are plain SQL named `NNN_description.sql`. `migrations/run.sh` applies each file once and records it in `schema_migrations`, so it is safe to run repeatedly.

## Documentation

`docs/requirements.md`, `docs/design/` (PlantUML), `docs/adr/` (architecture decisions), `docs/prompt-log.md`.
