using PayLink.Api.Wallets;

namespace PayLink.Api.Fees;

/// <summary>Strategy pattern: one class per way of pricing a payment.</summary>
public interface IFeeStrategy
{
    decimal Calculate(decimal amount);
}

public sealed class FixedFee(decimal fee) : IFeeStrategy
{
    public decimal Calculate(decimal amount) => fee;
}

public sealed class PercentageFee(decimal rate, decimal minimum) : IFeeStrategy
{
    // The minimum applies after rounding (D-13).
    public decimal Calculate(decimal amount) => Math.Max(MoneyAmount.RoundToCurrency(amount * rate), minimum);
}

public sealed class TieredFee(decimal threshold, decimal lowFee, decimal highFee) : IFeeStrategy
{
    public decimal Calculate(decimal amount) => amount <= threshold ? lowFee : highFee;
}

/// <summary>Waives the fee between two dates (inclusive), otherwise defers to the normal strategy.</summary>
public sealed class PromotionFee(IFeeStrategy normal, DateOnly start, DateOnly end, DateOnly day) : IFeeStrategy
{
    public decimal Calculate(decimal amount) => day >= start && day <= end ? 0m : normal.Calculate(amount);
}
