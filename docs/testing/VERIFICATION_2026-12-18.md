# Verification session, 18 December 2026

## Environment
.NET SDK 10.0.116 installed; **NuGet (api.nuget.org) unreachable**, so `dotnet restore`, build, tests, `dotnet format`
and coverage could **not** be run. No Docker daemon. **No test results and no coverage figure exist from this session.**

## Verified by running
- `scripts/check-coverage.py`: exercised on synthetic Cobertura files (80% passes, 60% fails, empty report fails). This tests the gate, not the project.
- `scripts/assert-no-skipped-tests.py`: exercised on synthetic TRX files (all passed OK; a skipped test fails; empty report fails).
- `.github/workflows/dotnet.yml` and `docker-compose.yml` parse as YAML; `scripts/deploy.sh` passes `bash -n`.
- Every domain file named in `check-coverage.py` exists.

## Changed (not compiled or run)
- Integration test attributes: with `PAYLINK_REQUIRE_INTEGRATION=true` (set in CI) tests are never skipped and fail with a clear message when `PAYLINK_TEST_DB` / `PAYLINK_TEST_RABBITMQ` is missing. Without it, behaviour is unchanged (visible skip).
- CI: no-skip assertion on the TRX report, 70% domain-logic coverage gate (scope in `scripts/check-coverage.py`, from D-22), compose validation, a `smoke-test` job (start stack, `/health`, `scripts/smoke.sh`); `deploy` now also needs `smoke-test`.
- Deployment: compose images are tagged `paylink-api:${IMAGE_TAG:-local}`; before this, every build overwrote the same image, so the old rollback (`IMAGE_TAG=<old> ... up --no-build`) had nothing to roll back to. `deploy.sh` now checks the previous tagged image exists and warns on empty secrets.

## Hard cases (brief 2.7): automated tests present
1 `HardCase1_SameRequestTwice_OnePaymentOneCharge` · 2 `HardCase2_SlowBiller_PaymentIsUnknown_AndMoneyStaysHeld` · 3 `HardCase3_AquaCoRefuses_HoldIsReleased`
4 `HardCase4_TwoSimultaneousPayments_BalanceCoversOne` · 5 `HardCase5_ProvidersDown_PaymentCompletes_ThenUndeliveredAfterThreeRetries` (ReliabilityTests)
6 `HardCase6_DuplicateSuccessCallback_CompletesOnce` · 7 `HardCase7_*` (2 tests, ReconciliationApiTests) · 8 `HardCase8_NewBiller_IsPaidEndToEnd_...` (NewBillerTests)
Names found by reading the source; whether they pass is unconfirmed.

## Risks to check on the first CI run
- The 70% gate counts only the files in `DOMAIN_FILES`. If the real figure is lower, add tests; do not shrink the list to pass.
- The `smoke-test` job has not been run; it relies on `scripts/smoke.sh` and the compose stack starting within about 2 minutes.
- Hard case 3 in the requirements mentions an SMS to the customer on failure; only the hold release is asserted by name.
