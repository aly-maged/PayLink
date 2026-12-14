using PayLink.Api.Wallets;

namespace PayLink.Api.Fees;

public sealed class FeeCalculator(FeeOptions options)
{
    public decimal Fee(string billerCode, string category, decimal amount, DateOnly day) =>
        StrategyFor(billerCode, category, day).Calculate(amount);

    public decimal Commission(decimal fee) => MoneyAmount.RoundToCurrency(fee * options.CommissionRate);

    private IFeeStrategy StrategyFor(string billerCode, string category, DateOnly day)
    {
        var rule = options.Categories[category];
        IFeeStrategy strategy = rule.Type switch
        {
            "Fixed" => new FixedFee(rule.Amount),
            "Percentage" => new PercentageFee(rule.Rate, rule.Minimum),
            "Tiered" => new TieredFee(rule.Threshold, rule.LowFee, rule.HighFee),
            _ => throw new InvalidOperationException($"Unknown fee rule type '{rule.Type}'."),
        };

        var promotion = options.Promotion;
        return promotion?.BillerCode == billerCode
            ? new PromotionFee(strategy, promotion.Start, promotion.End, day)
            : strategy;
    }
}
