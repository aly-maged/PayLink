# PayLink Phase 2 Database Review

**Review date:** 11 December 2026  
**Source reviewed:** `docs/design/er-diagram.puml`

## Current design inventory

The Phase 1 ER diagram declares 19 entities: `users`, `wallets`, `ledger_entries`, `holds`, `billers`, `biller_services`, `payments`, `idempotency_records`, `payment_events`, `refunds`, `fee_rules`, `fee_promotions`, `limit_settings`, `commissions`, `notifications`, `audit_logs`, `settlement_files`, `settlement_records`, and `reconciliation_items`.

The diagram is a design artifact only. The repository review found no database migration files or implemented schema. Do not treat the 19 diagram entities as proof that the database is already created.

## Review findings and implementation checks

| Area | Existing design direction | Check before migration/implementation |
|---|---|---|
| Wallet | One wallet per user; nullable user for PayLink wallet | Add/confirm constraints for one system wallet, currency and ownership; define how wallet opening is handled. |
| Ledger | Signed `numeric(19,2)` entries with AVAILABLE/HELD buckets | Use decimal types end-to-end; append entries rather than overwrite balances; ensure each money movement has an audit record. |
| Holds | One hold per payment, with ACTIVE/RELEASED/CAPTURED status | Enforce legal state transitions and prevent duplicate capture/release. |
| Payments | Unique reference and eight payment states | Add constraints/indexes for status, customer, service and created time as justified; enforce transitions in domain logic. |
| Idempotency | Unique `(requester_id, idempotency_key)` | Store request hash; same key + same payload returns original payment; same key + different payload returns conflict. Make record/payment creation atomic. |
| Biller catalog | Billers and services with JSON input fields and min/max amounts | Validate required input fields and service status; add unique biller code and suitable service uniqueness. |
| Fees | Fee rules and promotions | Define rule precedence, active date range, currency and exact decimal rounding rules. |
| Notifications | PENDING/SENT/UNDELIVERED and attempt count | Add retry scheduling/error metadata and idempotency key for each notification event. The brief expects retries then undelivered. |
| Audit | who/when/why/action | Ensure every money movement has an audit row; prevent ordinary application flows from editing/deleting audit history. |
| Reconciliation | Settlement files, records and difference items | Add uniqueness for imported file identity and biller/payment reference as appropriate; preserve source rows and review status. |

## Critical invariants to implement

1. Available wallet balance must never become negative, including under concurrent payment requests.
2. Wallet balance must be derived from ledger entries or maintained only through a rigorously atomic ledger-backed mechanism; never silently overwrite it.
3. Hold placement, ledger entries and payment state updates must be transactionally consistent.
4. Every amount uses exact decimal/numeric types; never use `float` or `double` for money.
5. Every money movement has an audit record identifying who/what, when and why.
6. Duplicate requests and callbacks must not cause duplicate charges, captures, refunds or completion side effects.
7. `Unknown` payments retain held funds until a later authoritative outcome; timeout alone is not proof of failure.

## Migration preparation checklist

- [ ] Confirm all 19 entities and relationships against Phase 1 requirements and instructor feedback.
- [ ] Specify PostgreSQL column types, nullability, defaults, foreign keys and check constraints.
- [ ] Define unique constraints and indexes for idempotency, payment references, holds and callback identities.
- [ ] Decide how ledger corrections and refunds are represented as compensating entries.
- [ ] Define transaction boundaries and concurrency strategy (for example, wallet row locking plus ledger writes in one transaction).
- [ ] Generate versioned migrations and test both fresh database creation and upgrade from the prior schema.
- [ ] Add integration tests for concurrent holds, duplicate idempotency keys and rollback on partial failure.

## Open questions

- Confirm the ER diagram's nullable `wallets.user_id` rule allows exactly one PayLink/system wallet.
- Confirm the intended uniqueness and retry behavior for TopUpNet callbacks.
- Confirm how a `Refund` row and compensating ledger entries relate to the payment's `REFUNDED` state.
- Confirm whether audit logs are append-only at the database permission level or enforced by application policy for this project.
