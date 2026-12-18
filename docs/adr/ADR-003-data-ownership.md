# ADR-003: Module Data Ownership

- **Status:** Accepted (team, 14 December 2026)
- **Date:** 11 December 2026 (accepted and amended 14 December 2026)

## Context

The Phase 1 ER diagram contains 19 proposed entities. Phase 2 requires clear module interfaces and an architecture decision about data ownership. Migrations `001` and `002` now create 16 of the 19 tables; the three reconciliation tables arrive with the Reconciliation module (migration `003`).

## Options considered

### Option A — Any module may read/write any table in the shared database

**Advantages:** Quick to prototype and simple to query across the whole schema.  
**Disadvantages:** Creates hidden coupling, allows modules to bypass business rules, and makes later service extraction difficult.

### Option B — Logical ownership by module in one PostgreSQL database (selected initially)

**Advantages:** Keeps one database operationally simple while enforcing clear ownership through repositories/interfaces and code boundaries. Supports later schema/service extraction.  
**Disadvantages:** Requires discipline; database constraints and cross-module reporting queries need explicit design.

### Option C — Separate database per module immediately

**Advantages:** Stronger physical isolation and independent evolution.  
**Disadvantages:** Adds distributed consistency and deployment complexity before the core workflows exist.

## Decision

Use **logical data ownership in one PostgreSQL database initially**. Each module owns writes to its entities and exposes application-level operations to other modules. Other modules must not directly update its tables. Physical database separation can be reconsidered for Notifications/Reconciliation if the service evolution requires it.

## Proposed ownership map

| Module | Owned entities in the Phase 1 ER diagram |
|---|---|
| Accounts & Wallet | `users`, `wallets`, `ledger_entries`, `holds` |
| Cross-cutting (append-only) | `audit_logs`: written only through `AuditWriter` (see amendment below) |
| Biller Catalog | `billers`, `biller_services` |
| Payment Processing | `payments`, `idempotency_records`, `payment_events`, `refunds` |
| Fees & Commissions | `fee_rules`, `fee_promotions`, `limit_settings`, `commissions` |
| Notifications | `notifications` |
| Reconciliation | `settlement_files`, `settlement_records`, `reconciliation_items` |
| Biller Integration | Owns adapter configuration/secrets and protocol-specific client behavior; it should not own wallet/payment business records. |

This map is a proposed logical ownership assignment based on the existing ER diagram. Confirm it against the complete requirements and instructor feedback before migrations are created.

## Amendment (14 December 2026): audit log is cross-cutting

Every module must audit its money movements and admin actions (FR-25), so assigning `audit_logs` to one module would force the others to break the ownership rule. Decision: `audit_logs` is a shared, append-only table that is written **only** through `PayLink.Api.Audit.AuditWriter`, inside the caller's own database transaction. No module updates or deletes audit rows. The Biller Catalog uses it today; Accounts & Wallet's inline audit insert moves to it when wallet holds are added.

Other reads stay allowed: for example the admin check reads `users.role` without owning `users`.

## Consequences

- Cross-module writes occur through the owning module's application interface.
- Database foreign keys may connect module-owned tables, but they do not grant another module permission to update those records.
- Audit records must be created for every money movement with actor/system, timestamp and reason.
- If a module is extracted, its data contract and migration strategy must be documented separately.

## Amendment (17 December 2026): reconciliation and messaging tables

The reconciliation tables arrived in migration `005` (`004` was taken by the velocity reset). Reconciliation reads `payments`, `payment_events` and `billers` and writes none of them. `outbox_messages` and `processed_messages` are shared infrastructure, written only through `Outbox` and `Inbox` inside the caller's transaction. See ADR-004.

## Amendment (18 December 2026): authentication, refund reasons, and reporting indexes

Migrations `006`–`008` extended the schema to **22 application tables** (plus `schema_migrations` created by `migrations/run.sh`, 23 tables total in PostgreSQL):

- `006_authentication.sql`: added auth/lockout/token-revocation columns to `users`, added `verification_requests` (owned by Accounts & Wallet / Security), and added database triggers enforcing append-only behavior on `audit_logs` (no `UPDATE`, `DELETE`, or `TRUNCATE`) and `ledger_entries` (no `UPDATE` or `DELETE`).
- `007_refund_reasons.sql`: added `request_reason` and `decision_reason` to `refunds` (owned by Payment Processing) to support the FR-27 customer refund request workflow.
- `008_audit_and_stats_indexes.sql`: added read indexes on `audit_logs` and `ledger_entries` for admin reporting (FR-25, FR-28). No ownership boundaries changed; `AdminReportingService` performs read-only queries.
