using PayLink.Api.Wallets;

namespace PayLink.Api.Tests;

public class MoneyAmountTests
{
    [Theory]
    [InlineData(1.00, true)]
    [InlineData(0.01, true)]
    [InlineData(0.00, false)]
    [InlineData(-1.00, false)]
    public void IsValidTopUp_OnlyAcceptsPositiveAmounts(decimal amount, bool expected)
    {
        Assert.Equal(expected, MoneyAmount.IsValidTopUp(amount));
    }

    [Fact]
    public void RoundToCurrency_UsesDecimalArithmetic()
    {
        var result = MoneyAmount.RoundToCurrency(0.10m + 0.20m);
        Assert.Equal(0.30m, result);
    }

    [Theory]
    [InlineData(0.125, 0.13)]
    [InlineData(0.135, 0.14)]
    [InlineData(2.675, 2.68)]
    [InlineData(0.124, 0.12)]
    public void RoundToCurrency_RoundsHalfUp(decimal amount, decimal expected)
    {
        Assert.Equal(expected, MoneyAmount.RoundToCurrency(amount));
    }
}
