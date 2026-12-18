# PayLink — 8-Minute Demo Script

> **Status notice:** This is a **script for a live or recorded presentation**. **No demo video file has been created or included in this archive.** Record the demo manually after starting the live stack and confirming all services are healthy.

- **Target duration:** 8 minutes (00:00 – 08:00)
- **Required scenarios:** (1) Pay a bill through a mock biller, (2) Failed payment and its refund, (3) CI/CD pipeline and deployment.
- **Pre-recorded fallback:** Keep a terminal ready with `scripts/smoke.sh` and saved GitHub Actions logs if the live network or laptop is slow.

---

## Pre-Demo Checklist (5 minutes before presenting)

1. `.env` created from `.env.example` with a valid `PAYLINK_JWT_SECRET` (32+ bytes), `PAYLINK_ADMIN_EMAIL`, `PAYLINK_ADMIN_PASSWORD`, and matching `ELECTROCO_SIGNING_SECRET`.
2. Full stack running and healthy:
   - `docker compose up -d --build` (Wait until `GET http://localhost:5100/health` returns `{"status":"healthy"}`).
   - GUI running: `dotnet run --project gui/PayLink.Gui` → open `http://localhost:5300`.
   - Mock billers reachable: `http://localhost:5200/notifications/sent`.
   - RabbitMQ Management UI ready in a browser tab: `http://localhost:15672` (`paylink` / your `RABBITMQ_PASSWORD`).
3. Browser tabs open:
   - Tab 1: PayLink GUI (`http://localhost:5300`) — signed out or ready to register a fresh customer (e.g. `sara.demo@example.com`).
   - Tab 2: Support session (or incognito window) signed into a `SUPPORT` account.
   - Tab 3: GitHub repository → **Actions** tab (showing `.github/workflows/dotnet.yml` and latest real run).
   - Tab 4: Terminal in repo root (for curl/health checks/outbox/notifications).
4. Optional: reset database if rehearsing repeatedly (`docker compose down -v && docker compose up -d --build`).

---

## Minute-by-Minute Script

### [00:00 – 01:00] Introduction & Architecture (1:00)

- **Show:** Slide/diagram or `docs/architecture/phase2-modules.puml` + running containers (`docker compose ps`).
- **Say:**
  > "PayLink is a utility bill-payment and digital wallet backend built with ASP.NET Core 9, PostgreSQL 17, RabbitMQ 4.1, and a lightweight web GUI. Customers pay electricity, water, and mobile top-ups from a ledger-backed EGP wallet — balances are always computed from immutable ledger entries, never stored in a mutable column. Core payments run inside a modular monolith for atomic transactions, while Notifications and Reconciliation run asynchronously through a transactional PostgreSQL outbox and RabbitMQ."
- **Quick proof:** Run `curl http://localhost:5100/health` → show `{"status":"healthy"}` and point out `paylink-db`, `paylink-rabbitmq`, `paylink-api`, and `paylink-mock-billers` running.

---

### [01:00 – 03:30] Scenario 1 — Paying a Bill Through a Mock Biller (2:30)

- **Show:** PayLink GUI (`http://localhost:5300`) — Customer view.
- **Steps:**
  1. **Register & Login (0:30):** Register `sara.demo@example.com` (role is always forced to `CUSTOMER`, verification `BASIC`, daily limit 5,000 EGP). Show the wallet starts at `0.00 EGP` available / `0.00 EGP` held.
  2. **Top up wallet (0:20):** Add `1,000.00 EGP` via `SIMULATED_CARD`. Point out the ledger entry `TOP_UP` in recent activity.
  3. **Inquire ElectroCo bill (0:40):** Go to **Pay a bill** → select **ElectroCo** (Electricity) → enter meter number `123456` → click **Inquire**.
     - **Highlight:** ElectroCo uses **API v2** (`v2/inquiries`, field `subscriber_meter_id`, amount returned in integer piasters `35000`, request signed with `HMAC-SHA256` using `X-ElectroCo-Timestamp` and `X-ElectroCo-Signature`). PayLink internally sees only `IBillerAdapter` and decimal EGP (`350.00 EGP`), plus fixed fee `2.50 EGP` = **`352.50 EGP`** total.
     - *(Optional 10 s callout)*: Mention Decision D-16 — paying a mismatched amount returns HTTP `422` without touching the wallet.
  4. **Confirm payment & show idempotency/ledger (0:40):** Click **Confirm Payment**.
     - Status becomes **`COMPLETED`**.
     - Wallet updates: available = **`647.50 EGP`**, held = **`0.00 EGP`**.
     - Open **Transactions / Ledger**: show `HOLD`, `HOLD_RELEASE`/`CAPTURE` (final charge), and fee entry.
     - Explain: each confirmation review uses one `Idempotency-Key` header so retrying on a flaky mobile network returns the original payment with zero double charge.
  5. **Asynchronous notification proof (0:20):** Show `curl http://localhost:5200/notifications/sent` in the terminal (or Support lookup by `PL-...` reference) showing queued/delivered SMS & push notifications triggered via the outbox + RabbitMQ event `payment.completed`.

---

### [03:30 – 05:45] Scenario 2 — Failed Payment and Its Refund (2:15)

- **Show:** Customer GUI + Support GUI / terminal.
- **Steps:**
  1. **Trigger biller refusal (0:45):** In **Pay a bill**, select **AquaCo** (Water, SOAP-style XML protocol) → enter account number ending in `000` (e.g. `123000`, which the mock refuses with ResultCode `17` / `51`) → Inquire (`350.00` + `2.50` fee = `352.50`) → **Confirm Payment**.
     - **Explain what happens inside the transaction:**
       1. `Initiated → FundsHeld` (352.50 EGP locked in wallet hold).
       2. `FundsHeld → SentToBiller` (XML sent to AquaCo).
       3. AquaCo refuses → `SentToBiller → Failed`.
       4. Hold is automatically released back to available balance → **`Failed → Refunded`**.
  2. **Show wallet & reason (0:30):**
     - Payment status is **`REFUNDED`**, showing the refusal reason from AquaCo.
     - Available balance is back to **`647.50 EGP`** and held balance is **`0.00 EGP`**.
     - Open **Refunds** view and **Ledger** to prove the full amount + fee were returned via append-only ledger entries.
  3. **Contrast with timeout / `UNKNOWN` (0:35):**
     - **Say:** "Crucially, silence is never treated as a failure. If a meter or account ends in `999`, the mock sleeps 12 s (past our 10 s timeout). PayLink transitions to **`UNKNOWN`** and keeps the money **held** — it never refunds automatically, because the biller may have taken the money. `RecoveryWorker` re-queries after 1, 5, and 15 minutes."
     - *(Optional live trigger if pacing allows, or curl `smoke` explanation; don't spend more than 20 s waiting on a 10 s timeout live!)*
  4. **Mention FR-27 customer refund request on a `COMPLETED` payment (0:25):**
     - Point out the **Refunds** screen / Support refund queue (`POST /api/payments/{id}/refund-requests` → Support approves/declines via `POST /api/support/refund-requests/{id}/approve|reject`).
     - Per Decision **D-01**, the payment stays `COMPLETED` (final state untouched), while a separate `refunds` row and new ledger entries return the funds, audited and notified asynchronously.

---

### [05:45 – 07:30] Scenario 3 — CI/CD Pipeline and Deployment (1:45)

- **Show:** `.github/workflows/dotnet.yml`, GitHub **Actions** tab, `docs/deployment.md`, and terminal.
- **Steps:**
  1. **Pipeline stages (0:45):** Walk through the three jobs in `.github/workflows/dotnet.yml`:
     - **`build-and-test`**: spins up real `postgres:17` and `rabbitmq:4.1-management` service containers; runs `dotnet format --verify-no-changes`, `dotnet build -c Release`, `migrations/run.sh`, `dotnet test` with `PAYLINK_REQUIRE_INTEGRATION=true`; asserts **zero skipped tests** (`scripts/assert-no-skipped-tests.py`); enforces **≥ 70% line coverage on domain logic** (`scripts/check-coverage.py`); validates `docker-compose.yml`; builds commit-SHA-tagged images.
     - **`smoke-test`**: starts the full Compose stack, waits for `GET /health`, and executes `scripts/smoke.sh` end to end (register → login → 401 checks → top-up → inquiry → D-16 mismatch → pay → idempotency → insufficient funds → AquaCo `000` refusal/refund → logout).
     - **`deploy`** (push to `main` only, `self-hosted` runner): runs `./scripts/deploy.sh` with `IMAGE_TAG=<github.sha>` and GitHub Actions secrets.
  2. **Health checks & rollback (0:35):** Show `scripts/deploy.sh`:
     - Waits up to 60 s (30 × 2 s) for `GET /health` (`SELECT 1` on PostgreSQL).
     - If unhealthy, automatically rolls back to the previous tagged `paylink-api:<old-sha>` image using `--no-build --no-deps api` and fails the job.
     - Briefly state **honest rollback limitations**: first deploy has no previous image, rollback restarts only `api` (not `mock-billers` or schema), migrations are forward-only/additive, and `/health` does not yet probe RabbitMQ or biller reachability.
  3. **Local vs. Cloud tradeoff (0:25):** Point out `docs/deployment.md`: self-hosted Docker Compose gives zero hosting cost and reproducible demo setup, whereas production would need managed HA PostgreSQL/RabbitMQ, container registry, secret manager, HTTPS/TLS, blue/green rollouts, and centralized observability.

---

### [07:30 – 08:00] Wrap-Up & Honest Status (0:30)

- **Say:**
  > "To summarize: all core payment safety guarantees — idempotency, row-locked holds, State-pattern lifecycle enforcement, append-only ledger/audit triggers, HMAC-signed ElectroCo v2 integration, RabbitMQ outbox messaging, and automated refund workflows — are implemented. Test and coverage gates are wired into CI; we also transparently document what still needs live GitHub Actions verification and team sign-off (such as ADR-004 and the 100 req/s load test). Thank you — happy to take questions."

---

## Backup Command: End-to-End Smoke Verification

If the browser UI stalls during Q&A, run the automated smoke suite live:

```bash
bash scripts/smoke.sh
```

It exercises health check, public billers, registration/login, 401 enforcement, top-up, inquiry, D-16 mismatch, successful payment, idempotent retry, insufficient funds, AquaCo `000` refusal + refund, and logout in ~10 seconds.
