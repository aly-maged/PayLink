# ADR-002: Communication Between PayLink Modules

- **Status:** Accepted (team, 14 December 2026)
- **Date:** 11 December 2026

## Context

PayLink modules need to coordinate payment processing, wallet holds/captures/releases, biller requests, notifications and reconciliation. Payment and wallet consistency is critical, while notification and reconciliation work should not delay a successful payment response.

## Options considered

### Option A — Direct synchronous calls for all module interactions

**Advantages:** Simple control flow, easy local debugging, immediate return values.  
**Disadvantages:** Tight runtime coupling; a slow or unavailable notification/reconciliation dependency can delay payment processing; retries can duplicate side effects unless carefully designed.

### Option B — Synchronous interfaces for core transactions plus asynchronous events for side effects (selected)

**Advantages:** Keeps wallet/payment decisions explicit and transactional; allows notification/reconciliation consumers to retry independently; reduces coupling between producers and consumers.  
**Disadvantages:** Eventual consistency; requires event persistence/delivery, idempotent consumers, retry and dead-letter handling, and monitoring.

## Decision

Use synchronous application interfaces for core operations that need an immediate result, especially payment orchestration and wallet ledger operations. Publish durable events for completed/failed payment outcomes and other facts consumed by Notifications and Reconciliation. Initially, an in-process event abstraction may be used while the core flow is developed; the Phase 2 architecture evolution must connect the relevant consumers through a message broker/event bus or equivalent service split running in Docker Compose.

## Rules

- Do not publish an event before the database transaction that creates its business fact is committed. Prefer a transactional outbox when the implementation supports it.
- Consumers must be idempotent; duplicate delivery must not duplicate an SMS side effect record or reconciliation action.
- Notification failure must not roll back a completed payment.
- Do not use asynchronous messaging to hide a decision that must be made atomically, such as whether a wallet has enough available funds to place a hold.
- Define event names, payload versioning, retry policy and dead-letter behavior in code/docs.

## Consequences

The core payment path remains easy to reason about, while Notifications and Reconciliation can evolve independently. The team must add integration tests for event publication/consumption and failure/retry behavior.
