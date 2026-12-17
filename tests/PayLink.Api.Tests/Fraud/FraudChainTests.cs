using PayLink.Api.Fraud.Legacy;

namespace PayLink.Api.Tests.Fraud;

/// <summary>FR-18, FR-19 and the blocked-account check, as a chain of rules.</summary>
public class FraudChainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly FraudContext Ok = new(Now, null, 0, 100m, 5m, 10000m, 0m, 5000m);
    private static readonly FraudRule Chain = FraudChain.Create();

    [Fact]
    public void NormalPayment_Passes() => Assert.Null(Chain.Check(Ok));

    [Fact]
    public void BlockedAccount_IsRejected() =>
        Assert.Contains("blocked", Chain.Check(Ok with { BlockedUntil = Now.AddMinutes(1) })!.Reason);

    [Fact]
    public void ExpiredBlock_Passes() => Assert.Null(Chain.Check(Ok with { BlockedUntil = Now.AddSeconds(-1) }));

    [Fact]
    public void FifthPaymentInAMinute_Passes() => Assert.Null(Chain.Check(Ok with { RecentPayments = 4 }));

    [Fact]
    public void SixthPaymentInAMinute_IsRejected_AndBlocksForTenMinutes() =>
        Assert.Equal(Now.AddMinutes(10), Chain.Check(Ok with { RecentPayments = 5 })!.BlockUntil);

    [Fact]
    public void AmountBounds_AreInclusive()
    {
        Assert.Null(Chain.Check(Ok with { Amount = 5m }));
        Assert.Null(Chain.Check(Ok with { Amount = 10000m, DailyLimit = 30000m }));
        Assert.NotNull(Chain.Check(Ok with { Amount = 4.99m }));
        Assert.NotNull(Chain.Check(Ok with { Amount = 10000.01m, DailyLimit = 30000m }));
    }

    [Fact]
    public void DailyLimit_AllowsExactlyTheLimit_AndRejectsAbove()
    {
        Assert.Null(Chain.Check(Ok with { SpentToday = 4900m }));
        Assert.Contains("Daily", Chain.Check(Ok with { SpentToday = 4900.01m })!.Reason);
    }
}
