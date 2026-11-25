# PayLink — Phase 1 Design Pack (simplified)

Sources: the official brief and `requirements.md` (D-01 to D-26). Diagrams are PlantUML; render with `plantuml docs/design/*.puml`.

| File | Shows |
|---|---|
| `use-case.puml` | Actors and 19 main use cases |
| `class-diagram.puml` | Core domain model |
| `pay-bill-sequence.puml` | Pay a bill: duplicate, rejection, confirm, refuse, timeout/Unknown |
| `refund-sequence.puml` | Refund a failed payment, plus customer refund of a Completed payment |
| `payment-state.puml` | 8 states, 9 transitions from brief §2.5 |
| `er-diagram.puml` | 19 tables |

## Design decisions
- **Lifecycle:** follows the brief, including `Failed → Refunded`. `Unknown` is never refunded automatically.
- **FR-27 refund of Completed payment (needs instructor confirmation):** payment stays Completed; a separate `Refund` row plus new ledger entries returns the money (D-01).
- **Ledger:** balances are sums of ledger entries (available/held buckets). PayLink's own wallet (a wallet with no user) receives fee income. Biller payouts are not modelled; they are checked through reconciliation.
- **Concurrency:** lock the wallet row, check the ledger sum, insert hold entries in one transaction.
- **Idempotency:** unique `(requester_id, idempotency_key)`; same key returns the original payment.
- **Payment created before fraud checks**, so `Initiated → Rejected` is recorded (D-23).
- **Retries:** `retry_count` / `next_retry_at` on the payment (+1, +5, +15 min).
- **Audit:** every ledger entry has an audit record (who, when, why).

## Open points for the instructor
Refund amount and commission reversal for FR-27; who may view audit records (assumed Admin); recovery if the system crashes between hold and send (no `FundsHeld → Failed` in the brief); TopUpNet with no callback.

## Patterns
Adapter and Factory (billers), Strategy (fees), State (payment), Chain of Responsibility (fraud checks), Observer (notifications), Command (re-query).

## Consistency
Same 8 payment states in class, state, sequence and ER diagrams. Same actors across use case and sequences. Every persisted class maps to a table. Settlement and reconciliation types match in class and ER.
