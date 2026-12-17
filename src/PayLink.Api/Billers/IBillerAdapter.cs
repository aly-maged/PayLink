namespace PayLink.Api.Billers;

public enum BillerOutcome
{
    Confirmed,
    Refused,
    /// <summary>Accepted; the result arrives later by callback.</summary>
    Pending,
    /// <summary>We do not know whether the biller received the money.</summary>
    NoAnswer,
}

public sealed record BillerResult(BillerOutcome Outcome, string? Message = null);

public sealed record BillerPayment(string Reference, IReadOnlyDictionary<string, string> Inputs, decimal Amount);

/// <summary>ADAPTER pattern: hides each biller's protocol behind one interface.</summary>
public interface IBillerAdapter
{
    /// <summary>Matches <c>billers.adapter_key</c>.</summary>
    string Key { get; }

    bool SupportsInquiry { get; }

    /// <summary>Amount due, or null if the biller could not answer.</summary>
    Task<decimal?> InquireAsync(IReadOnlyDictionary<string, string> inputs, CancellationToken cancellationToken);

    Task<BillerResult> PayAsync(BillerPayment payment, CancellationToken cancellationToken);

    /// <summary>What happened to an earlier payment. A biller without a status query never gives a definite answer.</summary>
    Task<BillerResult> QueryAsync(string reference, CancellationToken cancellationToken) =>
        Task.FromResult(new BillerResult(BillerOutcome.NoAnswer));
}

/// <summary>FACTORY: picks the adapter configured for a biller. A new biller needs no change here.</summary>
public sealed class BillerAdapterFactory(IEnumerable<IBillerAdapter> adapters)
{
    public IBillerAdapter? Find(string key) => adapters.FirstOrDefault(a => a.Key == key);
}
