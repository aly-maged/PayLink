
## Accounts & Wallet — initial Phase 2 slice

The first implementation slice adds customer account creation, EGP wallets, ledger-based balance reads, simulated-card/agent-cash top-ups, and audit records.

1. Start PostgreSQL with `docker compose up -d postgres`.
2. Apply `migrations/001_accounts_wallet_ledger.sql` to the `paylink` database.
3. Start the API with `dotnet run --project src/PayLink.Api`.

Endpoints:
- `POST /api/accounts`
- `GET /api/wallets/{walletId}`
- `POST /api/wallets/{walletId}/top-ups`
- `GET /api/wallets/{walletId}/ledger`

This is a coursework development slice. Authentication and authorization are not implemented yet; do not expose wallet endpoints publicly until wallet ownership checks are added.
