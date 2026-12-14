using System.Globalization;

namespace PayLink.Api.Fraud;

/// <summary>Bound from the "Limits" configuration section (brief section 2.6).</summary>
public sealed class LimitOptions
{
    public decimal DailyBasic { get; set; }
    public decimal DailyVerified { get; set; }
    public decimal SingleMin { get; set; }
    public decimal SingleMax { get; set; }
    public int VelocityMaxPayments { get; set; }
    public int VelocityWindowSeconds { get; set; }
    public int VelocityBlockMinutes { get; set; }
}

public sealed record FraudContext(
    decimal Amount, decimal ServiceMin, decimal ServiceMax, bool Verified, DateTimeOffset? BlockedUntil,
    DateTimeOffset? VelocityBlockedUntil, int RecentAttempts, decimal PaidToday, DateTimeOffset Now);

public sealed record FraudResult(bool Allowed, string? Reason = null, DateTimeOffset? BlockUntil = null);

/// <summary>Chain of Responsibility: each rule rejects the payment or passes it on.</summary>
public abstract class FraudCheck
{
    private FraudCheck? _next;

    public FraudCheck Then(FraudCheck next)
    {
        _next = next;
        return next;
    }

    public FraudResult Check(FraudContext context) =>
        Reject(context) ?? _next?.Check(context) ?? new FraudResult(true);

    protected abstract FraudResult? Reject(FraudContext context);

    protected static string Money(decimal amount) => amount.ToString("#,0.##", CultureInfo.InvariantCulture);
}

public static class FraudChain
{
    public static FraudCheck Build(LimitOptions limits)
    {
        // Order matters: an already blocked account must not have its block extended.
        var first = new BlockedAccountCheck();
        first.Then(new SinglePaymentCheck(limits))
            .Then(new VelocityCheck(limits))
            .Then(new DailyLimitCheck(limits));
        return first;
    }
}

public sealed class BlockedAccountCheck : FraudCheck
{
    protected override FraudResult? Reject(FraudContext context) =>
        context.BlockedUntil > context.Now || context.VelocityBlockedUntil > context.Now
            ? new FraudResult(false, "account blocked")
            : null;
}

public sealed class SinglePaymentCheck(LimitOptions limits) : FraudCheck
{
    protected override FraudResult? Reject(FraudContext context)
    {
        // Both the global range and the service's catalog range must hold (D-03).
        var min = Math.Max(limits.SingleMin, context.ServiceMin);
        var max = Math.Min(limits.SingleMax, context.ServiceMax);
        if (context.Amount < min)
            return new FraudResult(false, $"below minimum single payment of {Money(min)} EGP");
        if (context.Amount > max)
            return new FraudResult(false, $"above maximum single payment of {Money(max)} EGP");
        return null;
    }
}

public sealed class VelocityCheck(LimitOptions limits) : FraudCheck
{
    protected override FraudResult? Reject(FraudContext context) =>
        context.RecentAttempts >= limits.VelocityMaxPayments
            ? new FraudResult(false, "too many payments, account blocked",
                context.Now.AddMinutes(limits.VelocityBlockMinutes))
            : null;
}

public sealed class DailyLimitCheck(LimitOptions limits) : FraudCheck
{
    protected override FraudResult? Reject(FraudContext context)
    {
        var limit = context.Verified ? limits.DailyVerified : limits.DailyBasic;
        return context.PaidToday + context.Amount > limit
            ? new FraudResult(false, $"daily limit of {Money(limit)} EGP exceeded")
            : null;
    }
}
