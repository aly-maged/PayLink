# Architecture Decision Records (ADRs)

PayLink records key architectural decisions using lightweight ADRs. Team approvals are never fabricated: **ADR-001**, **ADR-002**, and **ADR-003** record team acceptance on 14 December 2026; **ADR-004** remains **Proposed** until the team explicitly signs off.

| ADR | Title | Status | Date | Summary |
|---|---|---|---|---|
| [ADR-001](ADR-001-architecture-style.md) | Initial Architecture Style | Accepted (team, 14 Dec 2026) | 11 Dec 2026 | Layered modular monolith first; evolve Notifications and Reconciliation asynchronously |
| [ADR-002](ADR-002-module-communication.md) | Communication Between PayLink Modules | Accepted (team, 14 Dec 2026) | 11 Dec 2026 | Synchronous interfaces for atomic money/payment writes; durable async events for side effects |
| [ADR-003](ADR-003-data-ownership.md) | Module Data Ownership | Accepted (team, 14 Dec 2026; amended 14, 17, 18 Dec 2026) | 11 Dec 2026 | Logical data ownership in one PostgreSQL database; cross-cutting `AuditWriter`, `Outbox`, and `Inbox` |
| [ADR-004](ADR-004-rabbitmq-messaging.md) | RabbitMQ for Notifications and Reconciliation | **Proposed (awaiting team acceptance)** | 17 Dec 2026 | Transactional PostgreSQL outbox + RabbitMQ (`paylink.events` topic exchange), retries, dead-letter queues, polling fallback |

## Notes on status

- All team acceptances reflect explicit notes recorded in the repository. None are instructor approvals.
- **ADR-004** is fully implemented in `src/PayLink.Api/Messaging/` and wired in `docker-compose.yml` and `.github/workflows/dotnet.yml`, but its status header remains **Proposed** because no explicit team sign-off record exists in the repository.
