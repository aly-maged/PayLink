using PayLink.Api.Fees;

namespace PayLink.Api.Tests;

public class FeeTests
{
    private static readonly DateOnly Today = new(2026, 12, 15);

    internal static FeeOptions Options(PromotionOptions? promotion = null) => new()
    {
        CommissionRate = 0.40m,
        Categories = new()
        {
            ["ELECTRICITY"] = new() { Type = "Fixed", Amount = 2.50m },
            ["WATER"] = new() { Type = "Fixed", Amount = 2.50m },
            ["MOBILE"] = new() { Type = "Percentage", Rate = 0.015m, Minimum = 1m },
            ["INTERNET"] = new() { Type = "Tiered", Threshold = 200m, LowFee = 2m, HighFee = 4m },
        },
        Promotion = promotion,
    };

    [Theory]
    [InlineData("ELECTRICITY", "350", "2.50")]
    [InlineData("WATER", "80", "2.50")]
    [InlineData("MOBILE", "100", "1.50")]
    [InlineData("MOBILE", "10", "1.00")]
    [InlineData("MOBILE", "103", "1.55")] // 1.545 rounds half-up (D-13)
    [InlineData("INTERNET", "200", "2.00")]
    [InlineData("INTERNET", "200.01", "4.00")]
    public void Fee_FollowsTheCategoryRule(string category, string amount, string expected)
    {
        var fee = new FeeCalculator(Options()).Fee("ANY", category, decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), Today);

        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), fee);
    }

    [Theory]
    [InlineData("ELECTROCO", "2026-12-10", "0")]
    [InlineData("ELECTROCO", "2026-12-20", "0")]
    [InlineData("ELECTROCO", "2026-12-09", "2.50")]
    [InlineData("ELECTROCO", "2026-12-21", "2.50")]
    [InlineData("AQUACO", "2026-12-15", "2.50")]
    public void Promotion_MakesOneBillerFree_InclusiveOfBothDates(string biller, string day, string expected)
    {
        var options = Options(new() { BillerCode = "ELECTROCO", Start = new DateOnly(2026, 12, 10), End = new DateOnly(2026, 12, 20) });
        var category = biller == "AQUACO" ? "WATER" : "ELECTRICITY";

        var fee = new FeeCalculator(options).Fee(biller, category, 350m, DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), fee);
    }

    [Theory]
    [InlineData("2.50", "1.00")]
    [InlineData("0", "0")]
    [InlineData("1.49", "0.60")]
    public void Commission_IsFortyPercentOfTheFee(string fee, string expected)
    {
        var commission = new FeeCalculator(Options()).Commission(decimal.Parse(fee, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), commission);
    }
}
