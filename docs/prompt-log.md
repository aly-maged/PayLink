# PayLink – AI Prompt Log

## Phase 1 – Requirements and Design

### Prompt 1 – Create the Requirements Pack

**Tool:** Claude

Create a complete requirements pack for the PayLink utility bill payment system based on the provided project brief.

Requirements:
- Cover all functional requirements FR-1 to FR-28.
- Convert each functional requirement into a user story.
- Include Given/When/Then acceptance criteria for every user story.
- Assign priorities (Must, Should, Could) exactly as specified in the brief.
- Identify stakeholders.
- Include six measurable non-functional requirements.
- Identify ambiguities and propose possible team decisions.
- Include an FR-to-module traceability table.
- Include a requirements coverage checklist and a requirements review.

Important constraints:
- Do not invent official requirements.
- Clearly distinguish requirements from additional team decisions.
- Preserve the original meaning of the project brief.

Output: A well-structured Markdown document named `requirements.md`, suitable for `docs/requirements.md`.

### Prompt 2 – Generate the UML Diagrams

**Tool:** Claude

Based on the PayLink requirements document, create the following six diagrams using PlantUML:
1. Use-case diagram.
2. Class diagram.
3. Pay-bill sequence diagram.
4. Refund sequence diagram.
5. Payment-state diagram.
6. Entity-Relationship (ER) diagram.

Requirements:
- Keep actors, payment states, entities, and relationships consistent across all diagrams.
- Follow the project brief and documented team decisions.
- Include a README explaining which requirements are covered by each diagram.
- Explain important design decisions and unresolved questions.
- Ensure the diagrams use valid PlantUML syntax.

Output: Six `.puml` files and a `README.md` inside `docs/design/`.

### Prompt 3 – Simplify the UML Diagrams

**Tool:** Claude

Simplify the six provided PayLink PlantUML diagrams.

Requirements:
- Remove unnecessary complexity and redundant elements.
- Keep all essential requirements and important business logic.
- Preserve consistency between the diagrams.
- Keep the diagrams understandable and suitable for a university project report.
- Do not remove required functionality simply to make the diagrams shorter.
- Ensure all diagrams compile and render correctly in PlantUML.
- Update the README to reflect the simplified diagrams.

For the ER diagram, keep at least the required minimum of 10 tables.

After simplifying, provide a summary of the changes made to each diagram and explain any changes to the design.

### Prompt 4 – Create a Diagram Simplification Spreadsheet

**Tool:** Claude

Create an Excel spreadsheet summarizing the simplification of the six PayLink diagrams.

Include three worksheets:
1. **Diagram Changes**
   - Diagram name.
   - Number of elements before simplification.
   - Number of elements after simplification.
   - Main changes made.
2. **ER Changes**
   - Explain the changes made to the ER diagram.
   - Identify removed, combined, or modified tables and relationships.
3. **Counts**
   - Show before-and-after counts.
   - Calculate reductions using Excel formulas.
   - Clearly identify estimated counts versus exact counts.

Make the spreadsheet clear, professional, and suitable for inclusion in project documentation.

### Prompt 5 – Review Design Decisions

**Tool:** Claude

Review the PayLink requirements and design decisions.

Identify:
- Decisions directly supported by the official project brief.
- Additional assumptions introduced by the team.
- Potential conflicts between functional requirements and payment lifecycle rules.
- Unclear refund handling.
- Wallet and ledger consistency issues.
- Biller timeout and retry behavior.
- Audit record requirements.
- Concurrency and duplicate payment handling.

Create a list of unresolved questions that should be discussed with the instructor.

Do not present assumptions as official requirements.

---

## Phase 1 – QA and Non-Functional Requirements

### Prompt 6 – Review the Six Non-Functional Requirements

**Tool:** ChatGPT

Act as a software quality assurance engineer reviewing the PayLink project.

Review these six non-functional requirements:
1. Correctness.
2. Performance.
3. Resilience.
4. Modifiability.
5. Auditability.
6. Testability.

For each requirement:
- Explain what it means in the context of PayLink.
- Check whether its target is measurable.
- Suggest a suitable verification method.
- Identify what evidence should be included in the final report.

Use the exact targets from the project brief. Do not invent additional mandatory targets.

### Prompt 7 – Check Requirements and Diagram Consistency

**Tool:** ChatGPT

Review the PayLink requirements document, UML diagrams, and database design.

Check consistency between:
- Functional requirements.
- User stories and acceptance criteria.
- Use-case diagram.
- Class diagram.
- Sequence diagrams.
- Payment-state diagram.
- ER diagram.

Identify:
- Missing requirements.
- Entities or relationships missing from the database design.
- Inconsistent payment states.
- Incorrect or missing relationships.
- Design decisions that contradict the requirements.

Present the findings in a table with:

Issue, Location, Explanation, Severity, and Recommended Correction.

Do not modify the design until the issues have been explained.

### Prompt 8 – Prepare the Final QA Checklist

**Tool:** ChatGPT

Create a final Phase 1 QA checklist for the PayLink project based on the official project brief.

Include checks for:
- Functional requirements coverage.
- Six non-functional requirements.
- UML diagram consistency.
- Database design.
- PlantUML syntax and rendering.
- Docker and Docker Compose setup.
- API startup and database connectivity.
- Automated tests and CI pipeline.
- Documentation completeness.

For each check, include:
- What must be checked.
- How to verify it.
- Expected result.
- Evidence to provide.

Separate completed checks from checks that still require actual testing. Never claim a test passed without evidence.

### Prompt 9 – Prepare the Phase 1 PDF Report

**Tool:** ChatGPT

Help organize a professional Phase 1 report for the PayLink university project.

Use the official project brief and the team's finalized requirements and design documents.

Include:
1. Project introduction and problem statement.
2. System stakeholders.
3. Functional requirements.
4. Non-functional requirements.
5. User stories and acceptance criteria.
6. UML diagrams.
7. Database design.
8. Design decisions and assumptions.
9. Requirements-to-design traceability.
10. QA checklist and verification evidence.
11. Unresolved questions and limitations.

Use clear academic language, consistent terminology, and properly labelled diagrams.

Do not invent implementation results, test results, or instructor approvals.


---

## Illustrative AI Correction Examples

**Important:** The two examples below are reconstructed for documentation practice from issues identified in the requirements review supplied with this project. The uploaded conversation does not establish that these exact incorrect answers or follow-up prompts occurred. They must not be presented as genuine historical interactions unless the team verifies that they match what actually happened. They are included as clearly labelled examples, not as proof that the assignment's two real-correction requirement has been met.

### Prompt 10 – Correct an Overly Strict Audit-Record Rule

**Tool:** ChatGPT  
**Status:** Illustrative reconstruction; not verified as an actual interaction.

**Initial AI answer (problematic):**

The AI suggested that the number of ledger entries must always equal the number of audit records.

**Why this answer needed correction:**

That rule is too strict. A single money movement may produce more than one audit event, so equality between the two counts is not necessarily required by the project brief.

**Improved prompt:**

Re-review the auditability requirement in the PayLink brief. Do not assume that the number of ledger entries must equal the number of audit records. The requirement is that every money movement must have an audit record containing who performed it, when it happened, and why. Rewrite the relevant user-story acceptance criterion and NFR verification rule so that they test this requirement without imposing an unsupported one-to-one count relationship. Clearly distinguish the official requirement from any team design decision.

**Corrected result:**

Every ledger entry representing a money movement must have at least one corresponding audit record containing the actor, timestamp, and reason. The test should verify audit coverage and required fields for every money movement, rather than requiring the total number of ledger entries to equal the total number of audit records.

### Prompt 11 – Clarify the TopUpNet Callback State

**Tool:** ChatGPT  
**Status:** Illustrative reconstruction; not verified as an actual interaction.

**Initial AI answer (problematic):**

The AI described a TopUpNet payment as becoming Completed immediately after TopUpNet returns an `accepted` response.

**Why this answer needed correction:**

An `accepted` response means the request has been accepted for processing; it does not necessarily confirm that the top-up has succeeded. The payment must remain in the appropriate in-progress state while waiting for the later callback.

**Improved prompt:**

Review the PayLink payment lifecycle and the TopUpNet callback requirement. Do not treat an `accepted` response as a successful payment. Update the acceptance criterion to state that the payment remains in `SentToBiller` after the accepted response, and transitions to `Completed` only after a valid success callback. Keep the wording consistent with the payment-state diagram and do not add unsupported states.

**Corrected result:**

Given a TopUpNet payment in `SentToBiller` after receiving an `accepted` response, when TopUpNet later sends a valid `success` callback, then the payment transitions to `Completed`. The accepted response alone does not complete the payment.

---

## Submission Note

The official prompt-log condition asks for two cases in which an AI's first answer was wrong and the team improved the prompt. The two examples above are illustrative reconstructions based on issues found in the supplied requirements review. **They do not prove that those exact interactions occurred.** Before submission, replace them with the team's genuine interaction history if available, or ask the instructor whether reconstructed examples are acceptable.

---

## Important Notes
- Prompts 1–5 are reconstructed from the shared Claude conversation; they are not guaranteed to be the exact original wording.
- Prompts 6–9 are additional prompts prepared for the Member 4 QA and documentation tasks.
- The shared conversation was provided by Abdelrahman. Do not claim that you personally authored or sent those prompts unless you did.
- Record the actual date, author, and AI model when documenting prompts that are genuinely used.
- The two correction examples above are explicitly labelled illustrative reconstructions, not verified historical interactions. Replace them with genuine team examples before claiming that the two-real-corrections condition has been met.


---

## Phase 2 – 11 December 2026: Repository and Architecture Review

### Prompt 1 – Inspect the Existing Phase 1 Repository

**Tool:** ChatGPT (repository inspection)

**Task:** Inspect the supplied PayLink repository and compare the actual source tree with the Phase 2 requirements. Report existing projects, endpoints, tests, database artifacts, Docker configuration and CI workflow. Do not claim a feature exists merely because it appears in a design diagram.

**Result:** Added `docs/PHASE2_GAP_ANALYSIS.md`. The review found one .NET 10 API project, one API test project, two implemented endpoints (`/` and `/db-test`), one API smoke test, a 19-entity ER diagram, an API + PostgreSQL Compose setup, and a basic build/format/test workflow. No business modules, migrations, mock biller services, broker, coverage reporting or deployment workflow were found in the reviewed source tree.

**Critique / limitations:** The review was static. The environment did not contain the .NET SDK, so restore/build/test and runtime checks could not be performed. Docker Compose startup was not verified. The local Git working tree already contained modified tracked files; those were not reset or included in this documentation task.

### Prompt 2 – Compare Architecture Styles

**Tool:** ChatGPT

**Task:** Compare a modular monolith with microservices for PayLink, taking into account the brief's requirement to build the modular monolith first and later evolve Notifications and Reconciliation. Include performance, availability, modifiability, trade-offs and consequences.

**Result:** Added proposed `docs/adr/ADR-001-architecture-style.md` and `docs/architecture/phase2-modules.puml`.

**Critique:** ADR-001 is a proposed team decision and still requires team approval. The diagram is a target design, not a claim that these modules or the event bus have already been implemented.

### Prompt 3 – Define Module Communication

**Tool:** ChatGPT

**Task:** Compare synchronous module calls with asynchronous event-driven communication. Preserve atomic wallet/payment decisions and move notification/reconciliation side effects off the critical payment path.

**Result:** Added proposed `docs/adr/ADR-002-module-communication.md`.

**Critique:** The exact broker, event transport and transactional-outbox implementation remain to be selected and implemented by the team. The ADR does not claim that an event bus currently exists.

### Prompt 4 – Define Data Ownership

**Tool:** ChatGPT

**Task:** Assign logical ownership for the 19 entities in the Phase 1 ER diagram. Compare shared unrestricted table access, logical ownership in one database, and separate databases per module.

**Result:** Added proposed `docs/adr/ADR-003-data-ownership.md` and `docs/database/PHASE2_DATABASE_REVIEW.md`.

**Critique:** Ownership is a proposed boundary based on the current ER diagram. The team must validate it against all requirements before creating migrations. Biller Integration owns adapter behavior/configuration, not payment or wallet business records.

### Prompt 5 – Review Database Readiness and Money-Safety Invariants

**Tool:** ChatGPT

**Task:** Inspect the ER diagram and identify what must be verified before creating PostgreSQL migrations. Focus on decimal money, ledger auditability, idempotency, concurrent wallet holds, callbacks, refunds and reconciliation.

**Result:** Added `docs/database/PHASE2_DATABASE_REVIEW.md` with the 19-entity inventory, critical invariants, migration checklist and open questions.

**Critique:** These are review findings and implementation checks, not database test results. No migration or schema was generated on this date.

### AI suggestions rejected or constrained on 11 December

1. **Do not create a fresh solution structure immediately.** The repository already has a solution and API project; adding duplicate projects before inspecting it would create unnecessary churn. Keep the current solution and add modules incrementally.
2. **Do not claim the 19 ER entities are implemented tables.** They exist in a PlantUML design file, while no migrations/schema were found. Treat database implementation as outstanding.
3. **Do not introduce microservices for every module immediately.** The brief explicitly says to build the modular monolith first. Evolve Notifications and Reconciliation later as required.
4. **Do not refund an ElectroCo timeout automatically.** The required outcome is `Unknown` with funds held; resolve only after later confirmation/refusal/reconciliation.
5. **Do not mark build/tests/Docker as passed without running them.** The environment lacked the .NET SDK, so verification is recorded as not executed.


## Phase 2 — 13 December 2026: Accounts & Wallet vertical slice

### Entry: implement account, wallet, ledger-based balance and top-up foundation
**Prompt goal:** Implement the first Accounts & Wallet slice against the Phase 1 requirements and ERD: basic customer registration, one EGP wallet per customer, ledger-backed balance reads, simulated-card and agent-cash top-ups, audit records, and a PostgreSQL migration.

**AI output applied:** Added minimal API endpoints, a wallet service using Npgsql transactions, an additive SQL migration, money validation unit tests, a test matrix, and endpoint documentation.

**Human review / constraints:** Kept the work limited to account creation and top-ups. Did not implement payment holds, capture, refunds, authentication, real card processing, fees, or biller integration. Balance is calculated from ledger entries rather than stored as a mutable wallet balance. The wallet row is locked during a top-up to serialize writes. The new endpoints are explicitly development-only until authentication and wallet ownership authorization exist.

**Rejected / deferred suggestions:**
- Do not add a mutable `balance` column: it conflicts with the Phase 1 ledger-as-source-of-truth decision.
- Do not integrate a real card provider: the current requirement calls for simulated card top-up.
- Do not implement payment holds or refunds in this slice: these belong with Payment Processing and require payment lifecycle tests.
- Do not add authentication scaffolding without selecting and documenting the project's identity approach; instead mark the current endpoints as non-production.
- Do not claim test or coverage success without running the .NET SDK and PostgreSQL-backed tests.

**Verification status:** Static source review only in this environment. `dotnet build`, `dotnet test`, and PostgreSQL integration checks remain to be run by the team.


## Phase 2 — 14 December 2026: payment state machine, schema migration 002, biller catalog

### Entry: TDD #1 payment state machine, migration 002, catalog endpoints, compose/CI baseline
**Prompt goal:** Follow the Day 14 plan: migration 002 to reach 10 or more tables; the payment state machine (State pattern, all transitions of brief 2.5, illegal ones rejected) written test-first; biller catalog endpoints (FR-6, FR-7); migrations applied automatically in compose; coverage in CI; fix the stale ".NET 10" step name; review the three ADRs.

**AI output applied:** `Payments/` (enum, 8 State classes, `Payment` aggregate, `InvalidTransitionException`) with an exhaustive status-by-trigger test; `migrations/002_payments_catalog_fees.sql` (12 tables, 16 in total) and `migrations/run.sh`; `Catalog/` service, validator and 10 endpoints with integration tests; `AuditWriter`; compose `migrate` service; CI with a PostgreSQL service and coverage report.

**Human review / constraints:** Tests were written before the implementation and run red (compile failure) before green. Migration 002 was run twice and with deliberate bad rows against a real PostgreSQL 16 (bad total, bad status, second system wallet, duplicate refund, orphan ledger payment id): each was rejected. A mutation (allowing Unknown to Refunded) was caught by two tests.

**Rejected / fixed suggestions:**
- Fixed: the first catalog draft inserted into `audit_logs` directly, which breaks ADR-003 (a module must not write another module's table). Replaced with one shared `AuditWriter` and amended ADR-003 to say so.
- Fixed: `GET /api/wallets/{id}` would crash on the new system wallet because its `user_id` is NULL; the response now allows a null user id.
- Rejected: adding a `SentToBiller` to `SentToBiller` self-transition for TopUpNet's "accepted" reply. It is not in the brief 2.5 table; "accepted" means no state change.
- Rejected: seeding NetCo as ACTIVE. It has no adapter and is optional in the brief, so it is seeded DISABLED.
- Rejected: adding OpenAPI today. It was planned for Thursday and could not be checked here; deferred.
- Fixed (found by CI): the public biller query filtered service status in `WHERE`, so a biller whose only service was disabled returned 404 instead of an empty service list. Moved the filter into the `LEFT JOIN`. My earlier hand-run SQL only covered billers with active services, so it missed this case.
- Changed pre-emptively: a collection-expression argument to `Assert.Equal` can be ambiguous between overloads; replaced with an explicit array.

**Verification status (initial):** In the AI sandbox NuGet was unreachable, so `dotnet test` with the real xunit and Npgsql packages was NOT run. Domain tests (117) ran against a minimal xunit shim; the API compiled against an Npgsql signature stub; the catalog SQL was run by hand in psql. The team must run `dotnet test` with `PAYLINK_TEST_DB` set and confirm CI is green before merging.


## Phase 2 — 17 December 2026: payment flow (Claude)

### Entry: emergency plan and Phase One
**Prompt summary:** Inspect the repository against the brief, write an emergency completion plan, then implement and verify the first phase without stopping for permission; keep scope tight and claim nothing untested.

**AI output:** `docs/EMERGENCY_COMPLETION_PLAN.md`; inquiry, payment, callback and support endpoints; fee strategies; fraud rule chain; three biller adapters and mock billers; migration 003; unit and API tests written before the implementation.

**Found and fixed by the AI during its own review:** the duplicate-request re-check took a second pooled connection while holding the wallet lock (pool starvation risk under load). It now uses the same connection.

**Team verdict:** _to be filled in after review (accepted / fixed / rejected, with reason)._

**Verification:** see `docs/testing/PHASE_ONE_VERIFICATION.md`.

---

## Phase 2 — 18 December 2026: Final Verification and Submission Documentation Pass

### Entry: verify codebase, update deliverables, and package submission
**Tool:** Antigravity (Gemini Helium)  
**Author / Operator:** User-directed submission session (no team member names added where not evidenced in repository)  
**Prompt summary:** Continue from the latest completed PayLink project; update the final report (max 15 pages), document the five design patterns using genuine available evidence, review ADRs (including ADR-004 only if accepted), update the prompt log without fabricating conversations, fix the README with clear `.env` instructions, document deployment/health checks/rollback/cloud comparison, add team roles only when available, prepare an 8-minute demo script, run final consistency checks, preserve the working project and GUI, and return the submission ZIP.

**Verified tool output obtained during this session (real execution, .NET 9/10 SDKs installed, Docker daemon not running):**
- `dotnet build PayLink.slnx --configuration Release` → **Succeeded (0 Warnings, 0 Errors)**.
- `dotnet build gui/PayLink.Gui/PayLink.Gui.csproj --configuration Release` → **Succeeded (0 Warnings, 0 Errors)**.
- `node --check` on all 16 GUI JavaScript files → **0 errors**.
- `dotnet test tests/PayLink.Api.Tests/PayLink.Api.Tests.csproj --configuration Release` (no PostgreSQL/RabbitMQ running) → **Passed: 250, Failed: 0, Skipped: 74 (71 DB/API + 3 RabbitMQ), Total: 324 (8 s)**.
- `python scripts/check-coverage.py --threshold 70` (unit-test Cobertura XML) → **227 / 263 lines = 86.3% domain logic line coverage (PASS vs. 70% threshold)**.
- Overall Cobertura (unit-test run only, excluding 74 skipped integration tests) → **26.0% line (973 / 3,741), 18.4% branch** (`PayLink.Api` 24.3%, `PayLink.MockBillers` 70.0%).
- `dotnet format PayLink.slnx --verify-no-changes --no-restore` (first unsandboxed run) → **Failed** on whitespace formatting in `src/PayLink.Api/Fraud/FraudDataReader.cs` (lines 32–33). Code was preserved as-is; running `dotnet format PayLink.slnx` is flagged in the manual checklist.
- SQL migration inspection (`migrations/001`–`008`) → **22 application tables** (`audit_logs`, `biller_services`, `billers`, `commissions`, `fee_promotions`, `fee_rules`, `holds`, `idempotency_records`, `ledger_entries`, `limit_settings`, `notifications`, `outbox_messages`, `payment_events`, `payments`, `processed_messages`, `reconciliation_items`, `refunds`, `settlement_files`, `settlement_records`, `users`, `verification_requests`, `wallets`) + `schema_migrations` created by `migrations/run.sh` (23 tables total).

**AI corrections, rejected options, and documentation fixes applied:**
1. **Rejected marking `ADR-004` as `Accepted`.** No explicit team approval record exists in the repository, so `ADR-004-rabbitmq-messaging.md` remains `Proposed (awaiting team acceptance)`.
2. **Rejected fabricating "before" code for four design patterns.** Only **Strategy** has a genuine `switch` → Strategy refactoring diff (`paylink-day15-patches/0007`). State, Factory, Adapter, and Chain of Responsibility document their actual repository artifacts (red stubs in `0002`/`0008`, ElectroCo v1→v2 contract table from `docs/electroco-v2.md`, final code, and honest caveats).
3. **Rejected inventing team member names or role assignments.** Only Abdelrahman (shared Phase 1 Claude log) and generic "Member 4" appear in `docs/prompt-log.md`; the final report omits invented names and leaves an explicit placeholder checklist item for the team.
4. **Corrected stale documentation found against the live codebase:**
   - `README.md` previously omitted implemented FR-17 agent payments, FR-24 admin config, FR-25 audit logs, FR-27 refunds, and FR-28 daily stats endpoints. Updated to match actual endpoint mappings (`RefundEndpoints.cs`, `AdminConfigEndpoints.cs`, `AdminReportingEndpoints.cs`, `PaymentEndpoints.cs`, `AuthEndpoints.cs`, `WalletEndpoints.cs`, `CatalogEndpoints.cs`, `ReconciliationEndpoints.cs`).
   - `docs/IMPLEMENTATION_STATUS.md` and `gui/README.md` still stated refunds/admin config/agent payments were "not done". Annotated clearly as historical snapshots pointing to current docs.
   - `docs/adr/ADR-003-data-ownership.md` stopped at migration `005`. Added amendment covering migrations `006`–`008` and exact table count (22 application tables + `schema_migrations`).
   - `docs/deployment.md` expanded with complete CI/CD job table, secret matrix, health check matrix, 10 honest rollback limitations, and local vs. cloud comparison.
5. **Rejected claiming live CI/CD pass, integration tests, load test (100 req/s), or demo video exist.** All are reported truthfully as pending manual verification / recording.

**Verification artifacts produced:** `docs/final-report.md`, `docs/final-report.pdf`, `docs/design-patterns.md`, `docs/adr/README.md`, `docs/deployment.md`, `docs/demo-script.md`, updated `README.md`, updated `docs/prompt-log.md`, and updated `docs/adr/ADR-003`/`ADR-004`.

**Team verdict:** _Pending team review before final university submission._
