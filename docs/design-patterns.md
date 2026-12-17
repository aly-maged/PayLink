# Design patterns in the code

| Pattern | Problem it solves here | Location |
|---|---|---|
| State | Only the transitions of brief 2.5 may happen | `src/PayLink.Api/Payments/PaymentState.cs` |
| Strategy | Fixed, percentage and tiered fees | `src/PayLink.Api/Fees/FeeCalculator.cs` |
| Factory | Build the fee strategy from a stored rule; pick a biller adapter | `Fees/FeeCalculator.cs`, `Billers/IBillerAdapter.cs` |
| Adapter | Three biller protocols behind one interface | `src/PayLink.Api/Billers/` |
| Chain of Responsibility | Blocked, velocity, amount and daily-limit checks | `src/PayLink.Api/Fraud/FraudChain.cs` |

**Still required by the brief, per pattern (team to write):** problem, code before, AI refactoring prompt and answer, your critique, final code.
These patterns were written directly with tests, so there is no "before" refactoring to quote. Do not invent one; ask your TA whether to present
a real refactoring (for example, replace one class with a `switch` version, then record an actual refactoring prompt and your critique of it).
