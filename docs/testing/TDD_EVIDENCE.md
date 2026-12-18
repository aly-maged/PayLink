# TDD evidence review (18 December 2026)

Scope: Payment State, Fee Strategies, Fraud Checks. Source: `paylink-day15-patches/` (12 patches). The ZIP contains no `.git`
directory, so the real repository history could not be inspected. Nothing here was run: no .NET/NuGet access in the review environment.

| Area | Evidence in the patches | Assessment |
|---|---|---|
| Payment State | 0002 `test(...) (red)` adds `PaymentStateTests` plus a `PaymentState` stub whose methods throw `NotImplementedException`; 0003 `feat(...)` implements it | Red-then-green order is present and the red commit would fail by design |
| Fee Strategies | 0004 and 0005 `(red)` add fee tests (0005: half-up rounding, D-13); 0006 `fix(money) (green)` changes `MoneyAmount`; 0007 `refactor` replaces a switch with strategies | Red, green, refactor are all present; 0004 also contains the `FeeCalculator`/`FeeOptions` production files |
| Fraud Checks | 0008 `test(fraud)` adds `FraudCheckTests` and a `FraudChecks.cs` stub (`throw new NotImplementedException()`); 0009 `feat(fraud)` implements the chain | Red-then-green order is present; 0008 is not labelled `(red)` |

## Limits of this evidence (stated, not hidden)
- The commit dates in the patches are seconds apart (for example 0002 at 00:22:30, 0003 at 00:22:34, 0005 at 00:23:07, 0006 at 00:23:09).
  That is consistent with a series assembled or reconstructed afterwards, not with cycles spread over working time. Nothing in the
  files proves a test run was observed failing before each implementation.
- The patches describe an earlier layout. Current files are named differently (`PaymentStateMachineTests.cs`, `FeeCalculatorTests.cs`,
  `FraudChainTests.cs`, `Fraud/FraudChain.cs`), so the patches cannot be applied to the current tree.
- The only recorded test runs are in `PHASE_ONE_VERIFICATION.md`: a red state (compile errors) before the Phase One implementation,
  and a run on a stand-in harness. They are not an independent TDD record of these three areas.

## What to do (honest options)
1. Present the patch series as what it is: an ordered red/green/refactor sequence, with the limits above.
2. For future work, commit the failing test first and keep real timestamps. Do not rewrite or backdate history.
3. To obtain real evidence, apply patches 0001-0009 one at a time to a scratch clone and run `dotnet test` after each; save the output.
   The red patches (0002, 0004, 0005, 0008) must fail and the following ones must pass.
