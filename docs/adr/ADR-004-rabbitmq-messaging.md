# ADR-004: RabbitMQ for Notifications and Reconciliation

- **Status:** Proposed (awaiting team acceptance — implemented in code, pending explicit team sign-off)
- **Date:** 17 December 2026 (reviewed against source 18 December 2026)
- **Implements:** ADR-001 (evolve these two modules) and ADR-002 (events through a broker)

## Context

The brief requires Notifications and Reconciliation to move to an event-driven or service-based style. A payment must not wait for, or fail because of, an SMS provider. Comparing a settlement file takes time proportional to its size. PostgreSQL and the broker cannot share a transaction.

## Options considered

| Option | For | Against |
|---|---|---|
| **RabbitMQ (selected)** | Durable queues, per-message acknowledgement, publisher confirms, TTL plus dead-lettering for retries, small to run in Compose, management UI | One more service to operate; no replay of acknowledged messages |
| Apache Kafka | Retained, replayable log; high throughput; ordering per partition | Heavier to operate; per-message retry and dead-lettering must be built; replay is not required |
| PostgreSQL polling only (the earlier state) | No new infrastructure; one transaction | Not a broker or a service split; polling latency; every new consumer reads another module's tables |
| In-process events or channels | Simplest | Lost on a crash; cannot be split into services |
| Redis Streams | Light; consumer groups | Durability depends on persistence settings; retry and dead-lettering are manual |
| Cloud queue service | Managed | Needs a cloud account; does not run fully in Compose |

## Decision

Use RabbitMQ with a transactional outbox. The modules stay in the API process (no service split); they are coupled to Payments and to file submission only through events.

### Why asynchronous

- **Notifications:** providers can be slow or down (hard case 5). The payment result must not depend on them.
- **Reconciliation:** the upload answers `202` at once; processing survives a restart and can be retried.

### Event flow

1. The business transaction writes its rows and an `outbox_messages` row together.
   - Payment completed or failed: two `notifications` rows with no `next_attempt_at` (held) and `payment.completed` or `payment.failed`.
   - File accepted: `settlement_files`, `settlement_records` and `settlement.submitted`.
2. The outbox publisher sends events to the durable topic exchange `paylink.events` as persistent messages and marks them published only after the broker confirms.
3. `paylink.notifications` consumer: releases the held rows and makes the first attempt.
4. `paylink.reconciliation` consumer: compares the file and stores the differences and the run status in one transaction.

Events carry ids only; consumers read current data from PostgreSQL.

## Reliability

- **Delivery is at least once. Exactly-once is not claimed.** A crash between a broker confirmation and the outbox update publishes again; a crash before an acknowledgement redelivers.
- **Duplicates:** each consumer inserts the message id into `processed_messages` in the same transaction as its work. Notification rows are also unique per payment, channel and template, and a completed reconciliation run is never processed again. A crash after the SMS provider accepted a message but before PayLink recorded it can still repeat that one SMS.
- **Broker down:** payments and uploads still succeed. Events wait in the outbox; workers reconnect every 3 s.
- **Consumer failure:** the message is copied to `<queue>.retry` (returns after 10 s), confirmed, then acknowledged. After `RabbitMq:MaxDeliveryAttempts` (default 10) it goes to `<queue>.dead`; a reconciliation run is then marked `FAILED`. Malformed messages are dead-lettered at once.
- **Persistence:** durable exchange and queues, persistent messages, a named volume and a fixed broker host name.
- **SMS and push retries are separate from message retries** and unchanged: one attempt plus three retries held in PostgreSQL, then `UNDELIVERED`.

## Consequences

- Notifications and file reports are eventually consistent.
- While the broker is down, new notifications and reconciliations wait.
- Dead-letter queues need monitoring; there is no alerting. A dead-lettered payment event leaves its notifications `PENDING` until it is published again (see README).
- A single broker node is a single point of failure; there is no clustering.
- `outbox_messages` and `processed_messages` grow and have no cleanup job.
- Changing the retry delay requires deleting the retry queues, because queue arguments are fixed at declaration.
- Without `RabbitMq:Host`, polling workers do the same work, for local development and tests.
