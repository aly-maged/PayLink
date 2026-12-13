# Day 2 test matrix — Accounts & Wallet

| Test | Type | Expected result | Status |
|---|---|---|---|
| Positive top-up amount accepted | Unit | true | Test added |
| Zero top-up rejected | Unit | false | Test added |
| Negative top-up rejected | Unit | false | Test added |
| Decimal arithmetic remains exact | Unit | 0.30m | Test added |
| Account creation creates user and wallet atomically | Integration | both rows exist or neither | Requires PostgreSQL test fixture |
| Duplicate phone number | Integration | HTTP 409 | Requires PostgreSQL test fixture |
| Valid simulated-card top-up | Integration | one AVAILABLE ledger entry and audit row | Requires PostgreSQL test fixture |
| Invalid top-up amount | API | HTTP 400 and no ledger entry | Requires PostgreSQL test fixture |
| Agent cash without agent ID | API | HTTP 400 | Requires PostgreSQL test fixture |
| Wallet balance derived from ledger | Integration | sums match inserted entries | Requires PostgreSQL test fixture |
| Unknown wallet | API | HTTP 404 | Requires PostgreSQL test fixture |
| Concurrent top-ups | Integration | both entries recorded; wallet row lock serializes writes | Requires PostgreSQL test fixture |

The test suite and database integration tests must be executed on a machine with the .NET 10 SDK and PostgreSQL/Docker. Do not report coverage until the pipeline produces it.
