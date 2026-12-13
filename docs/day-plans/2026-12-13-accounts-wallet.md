# PayLink — Day 2 Implementation (13 December 2026)

## Goal
Implement the first vertical slice of Accounts & Wallet: create a basic customer account and EGP wallet, record simulated-card or agent-cash top-ups as append-only ledger entries, and read available/held balances from the ledger.

## Scope for this day
- Customer registration with BASIC verification level.
- One EGP wallet per customer.
- Top-up by `SIMULATED_CARD` or `AGENT_CASH`.
- Ledger-based available and held balance query.
- Audit record for each top-up.
- Database migration for `users`, `wallets`, `ledger_entries`, and `audit_logs`.
- Unit tests for money validation and API/database integration tests when PostgreSQL is available.

## API endpoints
- `POST /api/accounts` — create a basic customer and wallet.
- `GET /api/wallets/{walletId}` — read available and held balances.
- `POST /api/wallets/{walletId}/top-ups` — record a simulated-card or agent-cash top-up.
- `GET /api/wallets/{walletId}/ledger` — list ledger entries.

## Acceptance criteria
1. Account creation creates a CUSTOMER user with BASIC verification and one EGP wallet in one database transaction.
2. A valid top-up creates exactly one positive AVAILABLE ledger entry.
3. A top-up and its audit record commit together or neither is committed.
4. Amounts must be greater than zero and have at most two decimal places.
5. Invalid methods and agent-cash requests without an agent ID are rejected.
6. Wallet balances are calculated from ledger entries; no mutable balance column is introduced.
7. Concurrent top-ups serialize on the wallet row.
8. Ledger entries are returned newest first.

## Explicitly out of scope today
- Authentication/authorization and customer ownership enforcement.
- Real payment-card processing.
- Payment holds, capture, release, refunds and payment orchestration.
- Fee calculation, commissions, fraud checks and biller integrations.
- Notifications and reconciliation.

## Verification commands
```bash
docker compose up -d postgres
# Apply the migration using psql or a PostgreSQL client:
psql "$PAYLINK_DATABASE_URL" -f migrations/001_accounts_wallet_ledger.sql
dotnet restore
dotnet build
dotnet test
docker compose up --build
```

## Notes / risks
- The current Phase 1 API has no authentication. These endpoints are a development slice and must not be exposed as production endpoints until identity and wallet ownership authorization are implemented.
- Simulated-card top-up is a coursework simulation, not a real card payment integration.
- The migration is additive and should be reviewed against the Phase 1 ERD before applying to any shared database.
