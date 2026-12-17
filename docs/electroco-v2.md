# ElectroCo API v2

## Status of this contract (read first)

The repository and project materials contain **no ElectroCo v2 specification**. They only state the change request:
*field names change, amounts change from EGP pounds to piasters, every request must be signed*
(`docs/EMERGENCY_COMPLETION_PLAN.md`, `docs/PHASE2_GAP_ANALYSIS.md`). The field names, paths, response codes and signing scheme below are
**defined by this project** so that the adapter and the mock agree exactly. They are not an official ElectroCo specification.
If ElectroCo publishes the real one, only the files listed under "ElectroCo integration" need to change.

## v1 (before) versus v2 (now)

| | v1 | v2 |
|---|---|---|
| Paths (under `Billers:ElectroCo:BaseUrl`) | `inquiry`, `payments`, `payments/{reference}` | `v2/inquiries`, `v2/payments`, `v2/payments/{reference}` |
| Inquiry request | `{"meterNumber"}` | `{"subscriber_meter_id"}` |
| Inquiry response | `{"amountDue": 350.00}` (EGP) | `{"response_code":"00","amount_due_piasters":35000}` |
| Payment request | `{"reference","meterNumber","amount"}` (EGP) | `{"merchant_reference","subscriber_meter_id","amount_piasters"}` |
| Payment / status response | `{"status":"paid"/"refused","reason"}` | `{"response_code","transaction_status","decline_reason","merchant_reference"}` |
| Authentication | none | `X-ElectroCo-Timestamp` and `X-ElectroCo-Signature` on every request |

PayLink's internal model is unchanged: `IBillerAdapter`, `BillerPayment(Reference, Inputs, decimal Amount)`, `BillerResult`.

### Response codes the adapter understands

| `transaction_status` | `response_code` | PayLink result |
|---|---|---|
| `SETTLED` | `00` | `Confirmed` |
| `DECLINED` | `05` (meter closed) or `14` (unknown meter) | `Refused`, message `ElectroCo refused: <decline_reason>` |
| `NOT_FOUND` (status query only) | `25` | `NoAnswer` |
| anything else, a code that contradicts the status, a missing field, invalid JSON, a non-2xx HTTP status, a timeout | | `NoAnswer` |

Inquiry needs `response_code` `00` and `amount_due_piasters` as a JSON **integer** (not `350.5`, not `"35000"`, not negative, not beyond Int64); otherwise the inquiry gives no amount (`null`).
The existing rule is kept: nothing unclear is ever "refused", because the biller may have taken the money; `NoAnswer` leaves the hold and lets the re-query decide.

## EGP and piasters

`ElectroCoMoney` (decimal arithmetic only, no `double`/`float`):

| PayLink (EGP) | ElectroCo v2 (piasters) |
|---|---:|
| 5.00 | 500 |
| 10.50 | 1,050 |
| 350.00 | 35,000 |
| 352.50 | 35,250 |

`ToPiasters` rejects negative amounts, more than two decimal places (for example `1.005`) and anything above `long.MaxValue` piasters (92,233,720,368,547,758.07 EGP is the largest accepted).
If a payment amount cannot be expressed, nothing is sent and the payment is `Refused` (the request never left PayLink, so ElectroCo cannot have taken money).
`FromPiasters` returns EGP with two decimals (`35000` becomes `350.00`) and rejects negative values. The database still stores `numeric(19,2)` EGP; nothing else was changed.

## Request signing

Every request (inquiry, payment, status query) carries:

* `X-ElectroCo-Timestamp`: Unix time in seconds, UTC.
* `X-ElectroCo-Signature`: lowercase hex `HMAC-SHA256(secret, canonical)`.

`canonical` is five lines joined by `\n`:

```
METHOD                      upper case, e.g. POST
PATH                        decoded absolute path as sent, e.g. /electroco/v2/payments
QUERY                       raw query string including "?", or empty
TIMESTAMP                   the same value as the timestamp header
SHA256_HEX(BODY)            lowercase hex SHA-256 of the exact body bytes; of nothing for GET
```

The adapter serializes the body once and signs and sends those same bytes. The mock rebuilds the canonical string from the bytes it received and
compares in constant time (`CryptographicOperations.FixedTimeEquals`). It answers `401` with `{"response_code":"401","message":...}`:

| message | cause |
|---|---|
| `signature_missing` | no signature header |
| `timestamp_invalid` | missing or not an integer |
| `timestamp_expired` | more than 300 s (setting `ElectroCo:MaxClockSkewSeconds`) from the server clock, past or future |
| `signature_invalid` | wrong secret, or the body, path, query, method or timestamp was changed |

Malformed v2 bodies (for example a decimal or string `amount_piasters`, a v1 body) answer `400`. A mock started without a secret answers `503` to everything.
Not implemented: replay protection inside the 300 s window (a real provider would add a nonce); this is a mock-level contract.
The signed path must reach the server unchanged, so a reverse proxy that rewrites the path would break verification.

## Configuration

| Setting | Where | Meaning |
|---|---|---|
| `Billers:ElectroCo:BaseUrl` | API (existing) | Base URL ending in `/electroco/`; the adapter appends `v2/...` |
| `Billers:ElectroCo:SigningSecret` | API (new), env `Billers__ElectroCo__SigningSecret` | HMAC secret. Required: **if missing, nothing is sent** and every call is `NoAnswer`/no amount (logged) |
| `ElectroCo:SigningSecret` | mock (new), env `ElectroCo__SigningSecret` | The same secret, for verification |
| `ElectroCo:MaxClockSkewSeconds` | mock (new, optional) | default 300 |
| `Billers:TimeoutSeconds` | API (existing) | unchanged; timeouts still produce `NoAnswer` |

`docker-compose.yml` passes `ELECTROCO_SIGNING_SECRET` from `.env` to both containers; the default `change-me-local-only` is a local-development placeholder like the existing PostgreSQL/RabbitMQ ones. Use a long random value anywhere else (`openssl rand -hex 32`). No real credential is in the repository or the ZIP.

## Tests

`tests/PayLink.Api.Tests/Billers/ElectroCoV2Tests.cs` (no database needed):

* Conversion: 5.00, 10.50, 350.00, 352.50, 0.01, 0 to piasters; back to EGP with two decimals; every piaster 0..200,000 round-trips; invalid precision, negative and overflow rejected; Int64 boundary.
* Signing: two vectors computed independently with Python; the signature changes with secret, method, path, query, timestamp and body.
* Field mapping on the wire: v2 field names, integer piasters with no decimal point, signed headers, GET status query.
* Bad replies: unknown status, contradicting codes, missing fields, v1-shaped replies, invalid JSON, HTTP 4xx/5xx, bad amounts, missing secret (nothing sent), unrepresentable amount (nothing sent, refused).
* Mock: valid signed inquiry, payment and status accepted; missing, wrong and garbage signatures, tampered body, tampered path, replayed on another method, expired and future timestamps all `401`; non-integer or non-positive piasters and v1 bodies `400`; v1 routes `404`; no secret `503`.
* Adapter against the real mock: inquiry 350.00; payment, refusal (meter ending `000`) and re-query; wrong secret never produces a refusal; timeout (`999` meter, slow mock, 1 s client timeout) gives `NoAnswer` and the signed re-query then returns `Confirmed`.

Existing API-level tests (`PaymentApiTests`, `ReliabilityTests`, and everything built on `TestApp`) are unchanged in behaviour and assertions; they now run through v2.
Only their setup gained the signing secret.

## Files changed

ElectroCo integration (`src/PayLink.Api/Billers/`):
* `ElectroCoAdapter.cs` (rewritten for v2: field mapping, piasters, signing, error handling; constructor now also takes `IConfiguration` for the secret)
* `ElectroCoMoney.cs` (new: EGP/piaster conversion)
* `ElectroCoRequestSigner.cs` (new: canonical request and HMAC)
* `ElectroCoV2Contract.cs` (new: wire records and code constants)

ElectroCo mock (`mocks/PayLink.MockBillers/`):
* `ElectroCoV2Mock.cs` (new: v2 endpoints and signature verification)
* `MockBillerHost.cs` (the three v1 ElectroCo routes and their two records replaced by one call to the v2 mock)

Tests (`tests/PayLink.Api.Tests/`):
* `Billers/ElectroCoV2Tests.cs` (new)
* `TestApp.cs`, `Payments/PaymentApiTests.cs`, `Payments/ReliabilityTests.cs` (setup only: shared test secret for mock and API; no assertion touched)

Configuration: `docker-compose.yml` (secret for `api` and `mock-billers`), `.env.example`.

Documentation: `docs/electroco-v2.md` (new), `README.md` (one section appended).

## Why nothing else changed

`PaymentService`, wallet and ledger, fees, fraud, notifications, reconciliation, RabbitMQ events, migrations and the other adapters only see `IBillerAdapter`, decimal EGP and `BillerResult`, which are unchanged. `HttpBillerAdapter` (the shared failure rules) and `BillerRegistration` needed no edit either: the typed client already supplies `IConfiguration`. No schema change was needed.
