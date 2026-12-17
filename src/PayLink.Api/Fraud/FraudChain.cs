namespace PayLink.Api.Fraud.Legacy;

/// <summary>Everything the rules need, loaded once. <c>RecentPayments</c> excludes the current one.</summary>
public sealed record FraudContext(DateTimeOffset Now, DateTimeOffset? BlockedUntil, int RecentPayments,
    decimal Amount, decimal MinAmount, decimal MaxAmount, decimal SpentToday, decimal DailyLimit);

/// <summary>Why a payment is rejected, and optionally until when the account must be blocked.</summary>
public sealed record FraudResult(string Reason, DateTimeOffset? BlockUntil = null);

/// <summary>CHAIN OF RESPONSIBILITY: each rule rejects the payment or passes it to the next one.</summary>
public abstract class FraudRule
{
    private FraudRule? _next;

    public FraudRule Then(FraudRule next)
    {
        _next = next;
        return next;
    }

    public FraudResult? Check(FraudContext context) => Evaluate(context) ?? _next?.Check(context);

    protected abstract FraudResult? Evaluate(FraudContext context);
}

public sealed class BlockedAccountRule : FraudRule
{
    protected override FraudResult? Evaluate(FraudContext c) =>
        c.BlockedUntil > c.Now ? new FraudResult("The account is blocked.") : null;
}

public sealed class VelocityRule(int maxPayments, TimeSpan blockFor) : FraudRule
{
    protected override FraudResult? Evaluate(FraudContext c) => c.RecentPayments >= maxPayments
        ? new FraudResult($"More than {maxPayments} payments in a short time.", c.Now + blockFor)
        : null;
}

public sealed class SingleAmountRule : FraudRule
{
    protected override FraudResult? Evaluate(FraudContext c) => c.Amount < c.MinAmount || c.Amount > c.MaxAmount
        ? new FraudResult(FormattableString.Invariant($"The amount must be between {c.MinAmount:0.00} and {c.MaxAmount:0.00} EGP."))
        : null;
}

public sealed class DailyLimitRule : FraudRule
{
    protected override FraudResult? Evaluate(FraudContext c) => c.SpentToday + c.Amount > c.DailyLimit
        ? new FraudResult(FormattableString.Invariant($"Daily limit of {c.DailyLimit:0.00} EGP would be exceeded."))
        : null;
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
