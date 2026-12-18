# PayLink GUI

A modern web-based GUI for PayLink, served by a tiny .NET host (`PayLink.Gui`). It talks only to the existing PayLink API. Nothing in `src/`, `tests/`, `mocks/`, `migrations/` or `docker-compose.yml` was changed.

```
Browser ──► PayLink.Gui (http://localhost:5300) ──/api/*──► PayLink.Api (http://localhost:5100)
            static pages + reverse proxy                     existing backend
```

The host serves the pages and forwards `/api/*` to the API, so the API needs no CORS changes. No NuGet packages and no npm: plain .NET plus plain JavaScript.

## Run it

1. Start the backend as usual (from the repository root):
   ```bash
   docker compose up --build
   ```
   The API answers on http://localhost:5100.
2. Start the GUI (needs the .NET 9 SDK, or newer):
   ```bash
   dotnet run --project gui/PayLink.Gui
   ```
   Your browser opens http://localhost:5300. Use `--no-browser` to stop that.

Settings are in `gui/PayLink.Gui/appsettings.json`: `Urls` (GUI address), `Gui:ApiBaseUrl` (where the API is), `Gui:OpenBrowser`, and the two seeded demo ids. Override with environment variables, e.g. `Gui__ApiBaseUrl=http://localhost:5100`.

## Signing in

The API issues a bearer token at `POST /api/auth/login` (email and password), and the GUI sends it on every call. Customers can register on the sign-in page; Support, Admin and Agent accounts are created by an administrator (`POST /api/admin/staff`) or by the first-run admin settings in the main README. The token is kept in `sessionStorage` and disappears when the tab is closed.

## Current GUI Views (`wwwroot/js/views/`)

The GUI now includes views for all implemented backend modules (updated beyond the initial prototype notes below):

- **Shared:** `login.js` (email/password login, registration, forced password change), `dashboard.js` (balance, held funds, quick top-up, recent ledger activity)
- **Customer:** `pay.js` (catalog browsing, dynamic input validation, bill inquiry, idempotent payment), `transactions.js` (payments & ledger), `refunds.js` (failed-payment automatic refunds and FR-27 customer refund requests on `COMPLETED` payments)
- **Agent:** `agent.js` (customer search, `AGENT_CASH` top-ups, pay on behalf of customer with 40% fee commission)
- **Support:** `support.js` (payment lookup by reference, notifications delivery status, block/unblock account, reconciliation CSV upload/reports, FR-27 refund request queue)
- **Admin:** `admin.js` (biller/service catalog CRUD), `adminConfig.js` (FR-24 fees, limits, promotions), `adminPeople.js` (staff management & customer verification requests), `adminReports.js` (FR-28 daily statistics & FR-25 filterable audit log viewer)

> **Historical note:** The two sections immediately below describe the original initial GUI pass before FR-17, FR-24, FR-25, FR-27, and FR-28 endpoints were added. See the main [`README.md`](../README.md) for the current endpoint list.

## What is implemented (initial pass snapshot)

- **Sign in / out**, validation messages, API online indicator.
- **Customer:** dashboard (balance, held funds, totals and recent activity from the wallet ledger, add funds), **pay a bill** (browse billers → service and inputs from the catalog, validated against each field's pattern → inquiry with fee and total → review → confirm → real status), **transactions** (payments with status filters, search and detail; wallet ledger with filters), **refunds** (status of failed or pending payments and funds returned).
- **Support:** payment lookup by reference (history timeline), **notifications** and delivery status, block/unblock account, **reconciliation** (upload CSV, live report).
- **Admin:** billers and services: create, edit, enable/disable, input-field editor.

Safety rules honoured: a payment is shown as successful only when the API says `COMPLETED`; "processing/awaiting biller" payments are polled every 5 s; each review uses one `Idempotency-Key`, so retrying after a network error cannot charge twice; pay is disabled when the wallet cannot cover the total.

## Known limitations (caused by what the API offers)

- **No refund endpoint.** Refunds are automatic in the backend (failed payment → hold released → `REFUNDED`). The Refunds page shows them; it has no "request refund" button because there is nothing to call.
- **No endpoint lists a customer's payments.** The Payments tab shows payments made *from this browser* (ids kept in local storage) with live status, plus a lookup by payment id. Wallet activity comes from the ledger and is complete.
- **Notifications** are only exposed to support, per payment reference, so customers do not have a notifications page.
- Names are not stored by the API, so a returning customer is shown as "Customer".
- Tokens live in `sessionStorage`; serve the GUI and API over HTTPS before exposing them publicly.
- Layout is designed for desktop; on a phone-width window the side menu is hidden.
