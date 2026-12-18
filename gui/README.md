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

The API has **no login endpoint**: it identifies the caller by the `X-Actor-Id` header (a user id) and checks that user's role. The GUI follows that, and verifies your id against the API before letting you in:

| Role | What you enter | Check made |
|---|---|---|
| Customer | user id + wallet id (shown when the account is created; "Create an account" is on the sign-in page) | wallet exists, belongs to that user, user is a CUSTOMER |
| Support | user id (seeded: `…0a2`, one click) | a support-only endpoint accepts it |
| Admin | user id (seeded: `…0a1`, one click) | an admin-only endpoint accepts it |

## What is implemented (all backed by real endpoints)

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
- `X-Actor-Id` is a development stand-in for authentication (see the main README): do not expose the API or the GUI publicly.
- Layout is designed for desktop; on a phone-width window the side menu is hidden.
