# Design Patterns in PayLink

This document covers the **five core design patterns** implemented in PayLink. Following the project's academic integrity policy, every section strictly uses **genuine available repository evidence** — no pre-pattern history, AI conversations, or refactoring diffs are fabricated.

| # | Pattern | Problem Solved | Location | Evidence Available |
|---|---|---|---|---|
| 1 | **State** | Enforce only the 9 valid transitions of brief §2.5; prevent illegal state jumps (e.g. `Unknown → Refunded`) | `src/PayLink.Api/Payments/PaymentState.cs` | Red/green patches `0002`–`0003` + final code + `PaymentStateMachineTests.cs` |
| 2 | **Strategy** | Separate fixed, percentage, and tiered pricing rules with half-up rounding (D-13) and promotion waiver | `src/PayLink.Api/Fees/FeeCalculator.cs` | **Genuine `switch` → Strategy refactoring diff** in patch `0007` + final code + `FeeCalculatorTests.cs` |
| 3 | **Factory** | Construct the right fee strategy from stored `fee_rules` rows; select the configured `IBillerAdapter` without branching in callers | `Fees/FeeCalculator.cs`, `Billers/IBillerAdapter.cs`, `Billers/BillerRegistration.cs` | Direct implementation + DI registration + `NewBillerTests.cs` (no "before" code exists) |
| 4 | **Adapter** | Hide three incompatible external biller protocols (HMAC-signed JSON/piasters, SOAP-style XML, async REST/callback) behind one interface | `src/PayLink.Api/Billers/` | Direct implementation + documented v1 → v2 contract evolution in `docs/electroco-v2.md` + `ElectroCoV2Tests.cs` |
| 5 | **Chain of Responsibility** | Run composable, ordered fraud/limit checks (blocked account → velocity → single amount → daily limit) and short-circuit on the first rejection | `src/PayLink.Api/Fraud/FraudChain.cs` | Red/green patches `0008`–`0009` + final code + `FraudChainTests.cs` |

> **Honest evidence note:** As recorded in `docs/testing/TDD_EVIDENCE.md`, `paylink-day15-patches/` contains 12 ordered patches whose timestamps are seconds apart (consistent with a series assembled or reconstructed afterward) and no `.git` directory is present in the archive. Only **Strategy** has a genuine `switch`-to-pattern refactoring diff (`0007`). State, Factory, Adapter, and Chain of Responsibility were written directly with tests (or stubbed red-then-green in patches `0002`/`0008`). Those limits are disclosed explicitly rather than invented.

---

## 1. State Pattern — Payment Lifecycle

### Problem
Brief §2.5 defines exactly **8 states** (`Initiated`, `FundsHeld`, `SentToBiller`, `Completed`, `Failed`, `Unknown`, `Rejected`, `Refunded`) and **9 allowed transitions**. Three states (`Completed`, `Rejected`, `Refunded`) are final. Most critically, an `Unknown` payment (e.g., after a biller timeout) **must never transition directly to `Refunded`** — it must become `Failed` first via confirmed refusal or reconciliation.

### Original Code / Available Evidence
No pre-pattern monolithic `if/else` or `switch` implementation exists in the archive. The earliest recorded artifact is patch `paylink-day15-patches/0002-test-payments-payment-state-machine-transitions-red.patch`, which defines the abstract contract as a failing stub:

```csharp
// From paylink-day15-patches/0002 (red stub)
public abstract class PaymentState
{
    public static PaymentState For(PaymentStatus status) => throw new NotImplementedException();
    public PaymentStatus On(PaymentEvent trigger) => throw new NotImplementedException();
}
```

### AI-Assisted Refactoring / Implementation
In patch `0003` (and refined in the current codebase), each state became a stateless singleton subclass of `PaymentState` overriding `Next(PaymentTrigger)`. An invalid trigger returns `null`, causing `Handle()` to throw `InvalidTransitionException`. In the final design (`docs/prompt-log.md`, 14 December 2026), an AI suggestion to add a `SentToBiller → SentToBiller` self-transition for TopUpNet's `"accepted"` reply was **rejected** because it does not exist in brief §2.5 — `"accepted"` simply leaves the state unchanged.

### Critique
- **Strengths:** Adding or reading allowed transitions per state is localized and impossible to bypass accidentally; stateless singletons allocate zero memory per call; `UnknownState` explicitly documents why `HoldReleased` is absent.
- **Trade-offs:** Adding a new state or trigger requires creating a class and updating `PaymentState.For`. The mapping table in `PaymentState.For` is still a central `switch`, though exhaustive over the enum.
- **FR-27 alignment:** Customer refunds of `Completed` payments do **not** violate `CompletedState.IsFinal = true`; per Decision D-01, `RefundService` writes separate `refunds` rows and ledger entries while keeping the payment `Completed`.

### Final Implementation (`src/PayLink.Api/Payments/PaymentState.cs`)
```csharp
public abstract class PaymentState
{
    public abstract PaymentStatus Status { get; }
    public virtual bool IsFinal => false;
    public PaymentState Handle(PaymentTrigger trigger) =>
        Next(trigger) ?? throw new InvalidTransitionException(Status, trigger);
    protected abstract PaymentState? Next(PaymentTrigger trigger);
    // PaymentState.For(PaymentStatus) maps all 8 enum values to singleton instances
}

public sealed class UnknownState : PaymentState
{
    public static readonly UnknownState Instance = new();
    public override PaymentStatus Status => PaymentStatus.Unknown;

    // Deliberately no HoldReleased: Unknown is never refunded directly, it must become Failed first.
    protected override PaymentState? Next(PaymentTrigger trigger) => trigger switch
    {
        PaymentTrigger.BillerLaterConfirmed => CompletedState.Instance,
        PaymentTrigger.BillerLaterRefused => FailedState.Instance,
        _ => null,
    };
}
```

---

## 2. Strategy Pattern — Fee Calculation

### Problem
PayLink applies different fee formulas by service category (brief §2.6): fixed (`2.50 EGP` for electricity/water), percentage (`1.5%`, minimum `1.00 EGP` for mobile top-up, rounded half-up per D-13), tiered (`2.00 EGP` up to `200.00 EGP`, `4.00 EGP` above for internet), plus a date-bounded zero-fee promotion for one biller.

### Original Code (`paylink-day15-patches/0007`, before diff)
This is the **genuine pre-refactoring code** preserved in patch `0007-refactor-fees-replace-the-switch-with-fee-strategies.patch`:

```csharp
// Before (patch 0007 diff)
public decimal Fee(string billerCode, string category, decimal amount, DateOnly day)
{
    var promotion = options.Promotion;
    if (promotion is not null && promotion.BillerCode == billerCode && day >= promotion.Start && day <= promotion.End)
        return 0m;
    var rule = options.Categories[category];
    switch (rule.Type)
    {
        case "Fixed":
            return rule.Amount;
        case "Percentage":
            return Math.Max(MoneyAmount.RoundToCurrency(amount * rule.Rate), rule.Minimum);
        case "Tiered":
            return amount <= rule.Threshold ? rule.LowFee : rule.HighFee;
        default:
            throw new InvalidOperationException($"Unknown fee rule type '{rule.Type}'.");
    }
}
```

### AI-Assisted Refactoring (`paylink-day15-patches/0007`, after diff)
AI refactoring (`AI: Claude` noted in patch header) replaced the procedural `switch` with `IFeeStrategy` implementations (`FixedFee`, `PercentageFee`, `TieredFee`, and a `PromotionFee` wrapper) selected inside `StrategyFor(...)`.

### Critique
- **Strengths:** Each pricing formula is isolated, self-contained, and unit-testable; adding a new pricing mode adds a class rather than modifying existing math.
- **Improvement in final production code:** The patch version introduced a `PromotionFee` decorator class that wrapped a single normal strategy. The final production code simplified this into a clean `promotionActive ? 0m : FeeStrategyFactory.Create(rule).Calculate(amount)` guard backed by PostgreSQL `fee_rules` and `fee_promotions` tables, eliminating unnecessary wrapping while keeping exact decimal half-up rounding (`MidpointRounding.AwayFromZero`).
- **Caveat:** `FeeStrategyFactory.Create` still uses `!` null-forgiving operators on nullable `FeeRule` fields (`rule.FixedFee!.Value`), relying on database check constraints and `AdminConfigService` validation to prevent nulls.

### Final Implementation (`src/PayLink.Api/Fees/FeeCalculator.cs`)
```csharp
public interface IFeeStrategy { decimal Calculate(decimal amount); }

public sealed class FixedFeeStrategy(decimal fee) : IFeeStrategy
{
    public decimal Calculate(decimal amount) => fee;
}

public sealed class PercentageFeeStrategy(decimal rate, decimal minimum) : IFeeStrategy
{
    public decimal Calculate(decimal amount) =>
        Math.Max(decimal.Round(amount * rate, 2, MidpointRounding.AwayFromZero), minimum);
}

public sealed class TieredFeeStrategy(decimal threshold, decimal lowFee, decimal highFee) : IFeeStrategy
{
    public decimal Calculate(decimal amount) => amount <= threshold ? lowFee : highFee;
}

public static class FeeCalculator
{
    public const decimal DefaultAgentCommissionRate = 0.40m;
    public static decimal Calculate(FeeRule rule, decimal amount, bool promotionActive) =>
        promotionActive ? 0m : FeeStrategyFactory.Create(rule).Calculate(amount);
    public static decimal CalculateCommission(decimal fee, decimal rate = DefaultAgentCommissionRate) =>
        fee <= 0m || rate <= 0m ? 0m : decimal.Round(fee * rate, 2, MidpointRounding.AwayFromZero);
}
```

---

## 3. Factory Pattern — Fee Strategies & Biller Adapters

### Problem
Callers (`PaymentService`, inquiry endpoint, recovery worker) must not know concrete strategy or biller adapter types. New billers should be pluggable by registering an adapter and adding catalog configuration, without editing `PaymentService` (NFR-4, hard case 8).

### Original Code / Available Evidence
No pre-Factory "before" version exists in the repository; both factories were written directly with tests (`FeeCalculatorTests.cs`, `NewBillerTests.cs`).

### AI-Assisted Implementation
Two focused factories decouple selection from execution:
1. **`FeeStrategyFactory`** (static factory in `Fees/FeeCalculator.cs`): converts a persisted `FeeRule` row into the corresponding `IFeeStrategy`.
2. **`BillerAdapterFactory`** (`Billers/IBillerAdapter.cs`): receives `IEnumerable<IBillerAdapter>` from ASP.NET Core DI (`BillerRegistration.AddBillers`) and matches `billers.adapter_key`.

### Critique
- **Strengths:** Adding a fourth biller requires writing one `IBillerAdapter` class, registering one line in `BillerRegistration.AddBillers()`, configuring its base URL, and inserting catalog rows. `NewBillerTests.cs` verifies that `BillerAdapterFactory` resolves a newly registered adapter with zero changes to `PaymentService`.
- **Minor trade-off:** `BillerAdapterFactory.Find(string key)` performs a linear `FirstOrDefault` scan (negligible for 3–20 billers; could use a dictionary if catalog size grew). Also, `BillerRegistration.cs` still has one registration line per adapter rather than assembly scanning — explicit, readable, and safe, though not literally zero code edits.

### Final Implementation (`src/PayLink.Api/Billers/IBillerAdapter.cs`)
```csharp
public sealed class BillerAdapterFactory(IEnumerable<IBillerAdapter> adapters)
{
    public IBillerAdapter? Find(string key) => adapters.FirstOrDefault(a => a.Key == key);
}
```

---

## 4. Adapter Pattern — External Biller Protocols

### Problem
Every utility company speaks a different wire protocol and error model:
- **ElectroCo** (Electricity): REST/JSON v2 API with renamed snake_case fields, amounts in integer **piasters**, and `HMAC-SHA256` request signing (`X-ElectroCo-Timestamp`, `X-ElectroCo-Signature`).
- **AquaCo** (Water): SOAP-style **XML** over HTTP with numeric result codes (`00`, `17`, `51`).
- **TopUpNet** (Mobile Top-Up): **Asynchronous** REST/JSON returning `"accepted"` and completing later via a token-authenticated callback (`POST /api/callbacks/topupnet`).

### Original Code / Available Evidence
The v1 C# source code of `ElectroCoAdapter` is not preserved in the archive, so it is not quoted here. However, `docs/electroco-v2.md` documents the **real v1 → v2 contract change** that tested NFR-4 (modifiability):

| Aspect | ElectroCo v1 (before) | ElectroCo v2 (now) |
|---|---|---|
| Paths | `inquiry`, `payments`, `payments/{reference}` | `v2/inquiries`, `v2/payments`, `v2/payments/{reference}` |
| Inquiry payload | `{"meterNumber"}` → `{"amountDue": 350.00}` (EGP) | `{"subscriber_meter_id"}` → `{"response_code":"00","amount_due_piasters":35000}` |
| Payment payload | `{"reference","meterNumber","amount"}` (EGP) | `{"merchant_reference","subscriber_meter_id","amount_piasters"}` |
| Auth headers | None | `X-ElectroCo-Timestamp` + `X-ElectroCo-Signature` (`HMAC-SHA256`) |

### AI-Assisted Refactoring / Evolution
Rewriting ElectroCo for v2 added `ElectroCoMoney.cs` (decimal-only EGP ↔ integer piasters), `ElectroCoRequestSigner.cs` (canonical 5-line HMAC-SHA256), and `ElectroCoV2Contract.cs`, and updated `ElectroCoAdapter.cs`. **Zero changes** were needed in `PaymentService`, `IBillerAdapter`, wallet/ledger, fees, fraud, notifications, reconciliation, or database migrations.

All three adapters extend the shared template base class `HttpBillerAdapter`, which enforces a critical money-safety rule: **any timeout, network error, non-2xx HTTP status, or unreadable JSON/XML becomes `BillerOutcome.NoAnswer`, never `Refused`**, keeping the wallet hold intact until confirmed.

### Critique
- **Strengths:** Real-world proof of NFR-4 via the ElectroCo v2 change; each adapter owns its own `HttpClient` instance (bulkhead isolation for NFR-3); consistent failure safety via `HttpBillerAdapter`.
- **Limitations:** As noted in `docs/electroco-v2.md`, the v2 field names and signing scheme are project-defined (no official ElectroCo spec existed in the brief), and replay protection inside the 300 s timestamp window (nonce store) is not implemented.

### Final Implementation (`src/PayLink.Api/Billers/IBillerAdapter.cs` & `ElectroCoAdapter.cs`)
```csharp
public interface IBillerAdapter
{
    string Key { get; }
    bool SupportsInquiry { get; }
    Task<decimal?> InquireAsync(IReadOnlyDictionary<string, string> inputs, CancellationToken cancellationToken);
    Task<BillerResult> PayAsync(BillerPayment payment, CancellationToken cancellationToken);
    Task<BillerResult> QueryAsync(string reference, CancellationToken cancellationToken) =>
        Task.FromResult(new BillerResult(BillerOutcome.NoAnswer));
}
```
See `src/PayLink.Api/Billers/ElectroCoAdapter.cs`, `AquaCoAdapter.cs`, `TopUpNetAdapter.cs`, and `HttpBillerAdapter.cs` for full protocol implementations.

---

## 5. Chain of Responsibility Pattern — Fraud & Limit Checks

### Problem
Before placing a wallet hold, every payment must pass an ordered sequence of fraud and regulatory checks (brief §2.6, FR-18, FR-19, FR-21):
1. Account is not blocked (`BlockedAccountRule`).
2. Velocity rule: more than 5 payments in 60 seconds blocks the account for 10 minutes (`VelocityRule`).
3. Single-payment min/max bounds (`5.00`–`10,000.00 EGP` and service catalog bounds) (`SingleAmountRule`).
4. Daily limit (`5,000.00 EGP` Basic / `30,000.00 EGP` Verified, Africa/Cairo day) (`DailyLimitRule`).

### Original Code / Available Evidence
No pre-pattern monolithic `if/else` method exists in the archive. Patch `paylink-day15-patches/0008-test-fraud-limit-velocity-and-blocked-account-rules-.patch` introduces the failing red tests and stub `FraudChecks.cs` (with `LimitOptions` and `FraudContext`), followed by the chain implementation in patch `0009`.

### AI-Assisted Implementation & Subsequent Fix
Each rule subclasses `FraudRule`, inspects a single immutable `FraudContext` loaded once from PostgreSQL, and either returns a `FraudResult(Reason, BlockUntil?)` or delegates to `_next?.Check(context)`.
A real post-verification fix (18 December 2026, migration `004_velocity_reset.sql`) was added when support unblocked an account: previously the rolling 60 s count could immediately re-block the user on their next payment. `WalletLedger.ResetVelocityWindowAsync` now updates `users.velocity_reset_at` on unblock.

### Critique
- **Strengths:** Rules are small, pure, deterministic (taking `context.Now`), and easy to reorder or extend without touching `PaymentService`. Short-circuiting ensures blocked accounts never trigger unnecessary limit checks or duplicate velocity blocks.
- **Trade-offs:** The chain returns only the **first** failing reason, not a list of all violations. That matches brief §2.5 ("clear failure reason") and keeps UX concise, though multi-error diagnostics would require collecting results instead of short-circuiting.

### Final Implementation (`src/PayLink.Api/Fraud/FraudChain.cs`)
```csharp
public abstract class FraudRule
{
    private FraudRule? _next;
    public FraudRule Then(FraudRule next) { _next = next; return next; }
    public FraudResult? Check(FraudContext context) => Evaluate(context) ?? _next?.Check(context);
    protected abstract FraudResult? Evaluate(FraudContext context);
}

public static class FraudChain
{
    public static FraudRule Create(int maxPayments = 5, int blockMinutes = 10)
    {
        var first = new BlockedAccountRule();
        first.Then(new VelocityRule(maxPayments, TimeSpan.FromMinutes(blockMinutes)))
            .Then(new SingleAmountRule())
            .Then(new DailyLimitRule());
        return first;
    }
}
```
