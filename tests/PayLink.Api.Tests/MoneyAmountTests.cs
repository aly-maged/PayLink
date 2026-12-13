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
}
