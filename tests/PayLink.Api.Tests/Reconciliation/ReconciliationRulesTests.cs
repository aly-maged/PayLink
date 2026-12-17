using PayLink.Api.Reconciliation;

namespace PayLink.Api.Tests.Reconciliation;

public class ReconciliationRulesTests
{
    [Theory]
    [InlineData("SETTLED", 10, "COMPLETED", 10, "")]
    [InlineData("FAILED", 10, "REFUNDED", 10, "")]
    [InlineData("SETTLED", 10, "FAILED", 10, "SETTLED_BUT_FAILED")]
    [InlineData("SETTLED", 10, "REFUNDED", 10, "SETTLED_BUT_FAILED")]
    [InlineData("SETTLED", 11, "COMPLETED", 10, "AMOUNT_MISMATCH")]
    [InlineData("SETTLED", 10, "UNKNOWN", 10, "STATUS_MISMATCH")]
    [InlineData("FAILED", 10, "COMPLETED", 10, "STATUS_MISMATCH")]
    [InlineData("SETTLED", 11, "REFUNDED", 10, "AMOUNT_MISMATCH,SETTLED_BUT_FAILED")]
    public void Differences(string fileStatus, int fileAmount, string status, int amount, string expected) =>
        Assert.Equal(expected, string.Join(",", ReconciliationRules.Compare(fileStatus, fileAmount, status, amount)));

    [Fact]
    public void PaymentNotFound_IsUnknownToPayLink() =>
        Assert.Equal(new[] { DifferenceType.UnknownToPayLink }, ReconciliationRules.Compare("SETTLED", 10m, null, null));
}
