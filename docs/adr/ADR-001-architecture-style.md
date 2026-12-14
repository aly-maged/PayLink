# ADR-001: Initial Architecture Style

- **Status:** Proposed for team approval
- **Date:** 11 December 2026
- **Decision owners:** PayLink project team

## Context

PayLink must deliver several business modules in a short university project schedule. The brief requires a layered or hexagonal modular monolith to be built first, then Notifications and Reconciliation must evolve to an event-driven or service-based style. The system must protect wallet correctness, isolate biller-specific protocols, and remain straightforward to test and run in Docker Compose.

## Options considered

### Option A — Layered modular monolith (selected)

Organize the application into clear modules with public interfaces and controlled dependencies. Deploy the core application as one API/process initially. Keep domain rules independent of ASP.NET Core, PostgreSQL and external biller protocols.

**Advantages**
- Lower deployment and operational complexity for the team.
- Easier local development, debugging and end-to-end testing.
- A single database transaction can protect related wallet/ledger/payment updates where appropriate.
- Module boundaries can be tested and later extracted selectively.

**Disadvantages / risks**
- Poor boundaries can create a tightly coupled monolith.
- A shared database can encourage modules to access each other's tables directly.
- Scaling individual modules independently is limited until they are extracted.

### Option B — Microservices from the beginning

Deploy each business module as an independent service with independent deployment and communication contracts.

**Advantages**
- Independent scaling and deployment.
- Strong potential for independent data ownership.
- Failures can be isolated when services are designed and operated correctly.

**Disadvantages / risks**
- More infrastructure, network failure modes, service discovery, observability and deployment work.
- Cross-service payment and wallet consistency becomes harder; distributed transactions or compensating workflows are needed.
- Slower to build and debug within the project deadline.
- Too much operational overhead before the domain behavior is implemented and tested.

## Decision

Select **Option A: a layered modular monolith for the core PayLink system**. Define module interfaces and keep domain logic independent from infrastructure. Build and test the core payment and wallet flow in this architecture first. Then evolve **Notifications and Reconciliation** through an event bus/message broker or an equivalent service split, as required by the brief.

## Quality attribute analysis

| Attribute | Expected effect | Risks and controls |
|---|---|---|
| Performance | In-process calls avoid network hops between core modules. | Measure the required 100 payments/second for one minute; optimize database transactions and indexes based on results. |
| Availability | Core payment flow has fewer distributed dependencies at first. | Isolate biller calls with timeouts; one biller's outage must not stop other billers. Move notification delivery off the critical payment path. |
| Modifiability | Clear module interfaces should localize biller and fee changes. | Enforce dependency direction and test that adding a biller changes only Biller Integration and configuration. |

## Consequences

- Modules must not call each other's infrastructure repositories directly.
- Cross-module communication should use application interfaces or explicit domain/integration events.
- Wallet and payment writes must use database transactions and concurrency controls.
- Notifications and Reconciliation must later consume events asynchronously; delivery must be idempotent.
- The team must revisit this decision if deployment or scaling evidence shows that additional services are justified.

## Approval

This ADR is a proposed team decision, not an instructor-approved decision. Record the team's approval and any changes here before implementation.
