namespace PayLink.Api.Wallets;

public static class MoneyAmount
{
    public static bool IsValidTopUp(decimal amount) => amount > 0m;

    // D-13: half-up (away from zero), the same rule the percentage fee uses.
    public static decimal RoundToCurrency(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
}
