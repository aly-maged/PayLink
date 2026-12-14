using PayLink.Api.Fraud;

namespace PayLink.Api.Tests;

public class FraudCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    internal static LimitOptions Limits() => new()
    {
        DailyBasic = 5000m,
        DailyVerified = 30000m,
        SingleMin = 5m,
        SingleMax = 10000m,
        VelocityMaxPayments = 5,
        VelocityWindowSeconds = 60,
        VelocityBlockMinutes = 10,
    };

    private static FraudContext Context(decimal amount = 100m) =>
        new(amount, ServiceMin: 5m, ServiceMax: 10000m, Verified: false, BlockedUntil: null,
            VelocityBlockedUntil: null, RecentAttempts: 0, PaidToday: 0m, Now);

    private static FraudResult Check(FraudContext context) => FraudChain.Build(Limits()).Check(context);

    [Theory]
    [InlineData("4.99", false)]
    [InlineData("5.00", true)]
    [InlineData("10000.00", false)] // within the single limit, but over the basic daily limit
    [InlineData("5000.00", true)]
    public void AmountLimits(string amount, bool allowed)
    {
        var result = Check(Context(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal(allowed, result.Allowed);
    }

    [Fact]
    public void AboveSingleMaximum_IsRejected()
    {
        var result = Check(Context(10000.01m) with { Verified = true });

        Assert.Equal("above maximum single payment of 10,000 EGP", result.Reason);
    }

    [Fact]
    public void DailyLimit_CountsWhatWasAlreadyPaid()
    {
        var result = Check(Context(200m) with { PaidToday = 4900m });

        Assert.Equal("daily limit of 5,000 EGP exceeded", result.Reason);
        Assert.True(Check(Context(200m) with { PaidToday = 4900m, Verified = true }).Allowed);
    }

    [Fact]
    public void FifthPaymentPasses_SixthBlocksForTenMinutes()
    {
        Assert.True(Check(Context() with { RecentAttempts = 4 }).Allowed);

        var sixth = Check(Context() with { RecentAttempts = 5 });

        Assert.False(sixth.Allowed);
        Assert.Equal(Now.AddMinutes(10), sixth.BlockUntil!.Value);
    }

    [Fact]
    public void BlockedAccount_IsRejectedWithoutExtendingTheBlock()
    {
        var result = Check(Context() with { VelocityBlockedUntil = Now.AddMinutes(1), RecentAttempts = 9 });

        Assert.Equal("account blocked", result.Reason);
        Assert.Null(result.BlockUntil);
        Assert.True(Check(Context() with { VelocityBlockedUntil = Now }).Allowed);
    }
}
