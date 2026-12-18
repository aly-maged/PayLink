using System.Globalization;
using PayLink.Api.Fees;

namespace PayLink.Api.Tests.Fees;

/// <summary>FR-16, brief 2.6, decisions D-13 (half-up) and D-14 (tier boundary).</summary>
public class FeeCalculatorTests
{
    private static readonly FeeRule Fixed = new("FIXED", 2.50m, null, null, null, null, null);
    private static readonly FeeRule Percentage = new("PERCENTAGE", null, 0.015m, 1.00m, null, null, null);
    private static readonly FeeRule Tiered = new("TIERED", null, null, null, 200m, 2m, 4m);

    private static decimal D(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("5", "2.50")]
    [InlineData("350", "2.50")]
    public void FixedFee_IgnoresAmount(string amount, string fee) =>
        Assert.Equal(D(fee), FeeCalculator.Calculate(Fixed, D(amount), promotionActive: false));

    [Theory]
    [InlineData("10", "1.00")]
    [InlineData("100", "1.50")]
    [InlineData("67", "1.01")]
    [InlineData("333", "5.00")]
    public void PercentageFee_RoundsHalfUp_AndAppliesMinimum(string amount, string fee) =>
        Assert.Equal(D(fee), FeeCalculator.Calculate(Percentage, D(amount), promotionActive: false));

    [Theory]
    [InlineData("199.99", "2")]
    [InlineData("200.00", "2")]
    [InlineData("200.01", "4")]
    public void TieredFee_UsesInclusiveThreshold(string amount, string fee) =>
        Assert.Equal(D(fee), FeeCalculator.Calculate(Tiered, D(amount), promotionActive: false));

    [Fact]
    public void Promotion_MakesFeeZero() =>
        Assert.Equal(0m, FeeCalculator.Calculate(Fixed, 350m, promotionActive: true));

    [Theory]
    [InlineData("2.50", "1.00")]
    [InlineData("1.85", "0.74")]
    [InlineData("1.01", "0.40")]
    [InlineData("1.04", "0.42")]
    [InlineData("0.00", "0.00")]
    public void Commission_IsFortyPercentOfFee_RoundedHalfUp(string fee, string expectedCommission) =>
        Assert.Equal(D(expectedCommission), FeeCalculator.CalculateCommission(D(fee)));
}
