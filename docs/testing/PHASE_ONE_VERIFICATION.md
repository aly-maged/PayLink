# Phase One (payment flow): verification, 17 December 2026

## Environment used (not the CI environment)
NuGet was unreachable. The code ran on .NET SDK 10.0.116 and PostgreSQL 16, with Npgsql 9.0.4 built from source and a small
stand-in for xunit and `WebApplicationFactory` (the harness is not part of the repository). The project targets .NET 9,
Npgsql 10.0.3, xunit 2.9.3 and PostgreSQL 17. **CI or a local run must confirm these results.**

## Results
| Check | Result |
|---|---|
| Existing tests before any change | 130 passed, 0 failed |
| New tests before implementation | Red: compile errors (types did not exist) |
| All tests after implementation | 160 passed, 0 failed, 0 skipped |
| Payment API tests repeated 3 times | 13 passed each time |
| Wallet lock removed on purpose | Hard cases 1 and 4 failed (`COMPLETED,COMPLETED`); lock restored |
| Real processes, default 10 s timeout | ElectroCo slow call `UNKNOWN` after 10.05 s; TopUpNet callback completed its payment |
| `dotnet format whitespace --verify-no-changes` | Passed (style and analyzer checks not run) |
| Not run | Docker build/compose, GitHub Actions, OpenAPI output, coverage, load test |

## Hard cases (brief 2.7)
1, 2, 4, 6: automated. 3: hold release and reason automated, **SMS missing**. 5, 7: not implemented.
8: automated (`NewBillerTests`: a new adapter is found by the factory with no code change).

## Known gaps in the payment flow
- A crash between sending to the biller and saving the answer leaves `SENT_TO_BILLER` with money held. No recovery job yet.
- `next_retry_at` is set, but no worker re-queries Unknown payments (FR-13 is partial).
- `POST /api/payments` does not check that the amount equals the inquired bill (decision D-16). The mock AquaCo refuses overpayment; partial payment is accepted.
- `X-Actor-Id` is not authentication.

## Fixes after the verification run (18 December), **not yet compiled or run**
No .NET SDK or NuGet access was available, so these were reviewed by hand only. Run `dotnet test PayLink.slnx` against PostgreSQL before relying on them.
- Unblock now resets the 60 s velocity window (migration `004_velocity_reset.sql`, `users.velocity_reset_at`); test `Unblock_ResetsTheVelocityWindow_SoTheNextPaymentIsNotBlockedAgain`.
- `MoneyAmount.RoundToCurrency` now rounds half-up, as D-13 says; theory test added.
- `ApplyResultAsync` no longer fails on a payment id that does not exist; it logs and returns.
- Hard case 8 has an automated test.

## Still open
- Decision D-16 says that for ElectroCo and AquaCo the payment amount is the inquired bill. The code does not enforce it, and many tests rely on that (they pay 10 or 100 EGP against the mock's fixed 350 EGP bill). Enforcing it means making the mock bill depend on the number and rewriting those tests, or changing D-16.
