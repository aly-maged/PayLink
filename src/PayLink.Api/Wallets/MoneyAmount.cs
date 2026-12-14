namespace PayLink.Api.Wallets;

public static class MoneyAmount
{
    public static bool IsValidTopUp(decimal amount) => amount > 0m;

    public static decimal RoundToCurrency(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
}
