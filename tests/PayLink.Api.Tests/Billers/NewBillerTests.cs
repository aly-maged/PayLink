using PayLink.Api.Billers;

namespace PayLink.Api.Tests.Billers;

/// <summary>Hard case 8: a new biller is one new adapter plus registration; the factory and the payment flow are unchanged.</summary>
public class NewBillerTests
{
    private sealed class NewCoAdapter : IBillerAdapter
    {
        public string Key => "newco";
        public bool SupportsInquiry => true;

        public Task<decimal?> InquireAsync(IReadOnlyDictionary<string, string> inputs, CancellationToken cancellationToken) =>
            Task.FromResult<decimal?>(10m);

        public Task<BillerResult> PayAsync(BillerPayment payment, CancellationToken cancellationToken) =>
            Task.FromResult(new BillerResult(BillerOutcome.Confirmed));
    }

    [Fact]
    public async Task NewAdapter_IsFoundByKey_WithoutChangingTheFactory()
    {
        var factory = new BillerAdapterFactory([new NewCoAdapter()]);

        var adapter = factory.Find("newco");

        Assert.NotNull(adapter);
        var result = await adapter.PayAsync(new BillerPayment("PL-1", new Dictionary<string, string>(), 10m), CancellationToken.None);
        Assert.Equal(BillerOutcome.Confirmed, result.Outcome);
    }

    [Fact]
    public void UnknownKey_IsNotFound()
    {
        var factory = new BillerAdapterFactory([new NewCoAdapter()]);

        Assert.Null(factory.Find("netco"));
    }
}
