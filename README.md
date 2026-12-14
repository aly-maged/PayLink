
## Accounts & Wallet — initial Phase 2 slice

The first implementation slice adds customer account creation, EGP wallets, ledger-based balance reads, simulated-card/agent-cash top-ups, and audit records.

Run the whole stack (migrations are applied automatically):

```bash
cp .env.example .env
docker compose up --build
```

The API listens on http://localhost:5100. Deployment: see [docs/deployment.md](docs/deployment.md).

Endpoints:
- `POST /api/accounts`
- `GET /api/wallets/{walletId}`
- `POST /api/wallets/{walletId}/top-ups`
- `GET /api/wallets/{walletId}/ledger`
- `POST /api/payments` (needs an `Idempotency-Key` header; holds the money, the biller call is not built yet)
- `GET /api/payments/{paymentId}`
- `GET /health`
- `GET /api/billers`
- `POST /api/admin/billers`, `PUT /api/admin/billers/{id}`
- `POST /api/admin/billers/{billerId}/services`, `PUT /api/admin/services/{id}`

Admin calls need the header `X-Admin-Id: 30000000-0000-0000-0000-000000000001` (demo admin).

Smoke test a running stack with `./scripts/smoke.sh`.

This is a coursework development slice. Authentication and authorization are not implemented yet; do not expose wallet endpoints publicly until wallet ownership checks are added.
