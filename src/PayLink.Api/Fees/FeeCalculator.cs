namespace PayLink.Api.Fees;

/// <summary>One row of <c>fee_rules</c>.</summary>
public sealed record FeeRule(string Strategy, decimal? FixedFee, decimal? Percentage, decimal? MinimumFee,
    decimal? TierThreshold, decimal? TierLowFee, decimal? TierHighFee);

/// <summary>STRATEGY pattern: one class per way of pricing a payment.</summary>
public interface IFeeStrategy
{
    decimal Calculate(decimal amount);
}

public sealed class FixedFeeStrategy(decimal fee) : IFeeStrategy
{
    public decimal Calculate(decimal amount) => fee;
}

public sealed class PercentageFeeStrategy(decimal rate, decimal minimum) : IFeeStrategy
{
    // D-13: round half-up to 2 decimals, then apply the minimum.
    public decimal Calculate(decimal amount) => Math.Max(decimal.Round(amount * rate, 2, MidpointRounding.AwayFromZero), minimum);
}

public sealed class TieredFeeStrategy(decimal threshold, decimal lowFee, decimal highFee) : IFeeStrategy
{
    public decimal Calculate(decimal amount) => amount <= threshold ? lowFee : highFee;
}

/// <summary>FACTORY: builds the strategy that a stored rule describes.</summary>
public static class FeeStrategyFactory
{
    public static IFeeStrategy Create(FeeRule rule) => rule.Strategy switch
    {
        "FIXED" => new FixedFeeStrategy(rule.FixedFee!.Value),
        "PERCENTAGE" => new PercentageFeeStrategy(rule.Percentage!.Value, rule.MinimumFee!.Value),
        "TIERED" => new TieredFeeStrategy(rule.TierThreshold!.Value, rule.TierLowFee!.Value, rule.TierHighFee!.Value),
        _ => throw new InvalidOperationException($"Unknown fee strategy '{rule.Strategy}'."),
    };
}

public static class FeeCalculator
{
    public const decimal DefaultAgentCommissionRate = 0.40m;

    public static decimal Calculate(FeeRule rule, decimal amount, bool promotionActive) =>
        promotionActive ? 0m : FeeStrategyFactory.Create(rule).Calculate(amount);

    // D-13: commission is 40% of the service fee, rounded half-up to 2 decimal places.
    public static decimal CalculateCommission(decimal fee, decimal rate = DefaultAgentCommissionRate) =>
        fee <= 0m || rate <= 0m ? 0m : decimal.Round(fee * rate, 2, MidpointRounding.AwayFromZero);
}
