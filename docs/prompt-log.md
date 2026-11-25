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

