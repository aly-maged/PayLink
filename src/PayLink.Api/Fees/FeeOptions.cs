namespace PayLink.Api.Fees;

/// <summary>Bound from the "Fees" configuration section (brief section 2.6).</summary>
public sealed class FeeOptions
{
    public decimal CommissionRate { get; set; }
    public Dictionary<string, FeeRuleOptions> Categories { get; set; } = [];
    public PromotionOptions? Promotion { get; set; }
}

public sealed class FeeRuleOptions
{
    public string Type { get; set; } = "";
    public decimal Amount { get; set; }
    public decimal Rate { get; set; }
    public decimal Minimum { get; set; }
    public decimal Threshold { get; set; }
    public decimal LowFee { get; set; }
    public decimal HighFee { get; set; }
}

public sealed class PromotionOptions
{
    public string BillerCode { get; set; } = "";
    public DateOnly Start { get; set; }
    public DateOnly End { get; set; }
}
