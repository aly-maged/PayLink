using System.Text.Json;
using System.Xml;

namespace PayLink.Api.Billers;

/// <summary>
/// Shared failure handling. A timeout, network error, error status or unreadable reply never means "refused":
/// the biller may have taken the money, so the result is NoAnswer and the hold stays.
/// </summary>
public abstract class HttpBillerAdapter(HttpClient http, ILogger logger) : IBillerAdapter
{
    protected HttpClient Http { get; } = http;

    public abstract string Key { get; }
    public virtual bool SupportsInquiry => true;

    public async Task<decimal?> InquireAsync(IReadOnlyDictionary<string, string> inputs, CancellationToken cancellationToken)
    {
        try { return await InquireCoreAsync(inputs, cancellationToken); }
        catch (Exception e) when (IsNoAnswer(e)) { logger.LogWarning(e, "{Biller} inquiry failed", Key); return null; }
    }

    public async Task<BillerResult> PayAsync(BillerPayment payment, CancellationToken cancellationToken)
    {
        try { return await PayCoreAsync(payment, cancellationToken); }
        catch (Exception e) when (IsNoAnswer(e))
        {
            logger.LogWarning(e, "{Biller} gave no usable answer for {Reference}", Key, payment.Reference);
            return new BillerResult(BillerOutcome.NoAnswer);
        }
    }

    public async Task<BillerResult> QueryAsync(string reference, CancellationToken cancellationToken)
    {
        try { return await QueryCoreAsync(reference, cancellationToken); }
        catch (Exception e) when (IsNoAnswer(e))
        {
            logger.LogWarning(e, "{Biller} status query failed for {Reference}", Key, reference);
            return new BillerResult(BillerOutcome.NoAnswer);
        }
    }

    protected abstract Task<BillerResult> QueryCoreAsync(string reference, CancellationToken cancellationToken);
    protected abstract Task<decimal?> InquireCoreAsync(IReadOnlyDictionary<string, string> inputs, CancellationToken cancellationToken);
    protected abstract Task<BillerResult> PayCoreAsync(BillerPayment payment, CancellationToken cancellationToken);

    private static bool IsNoAnswer(Exception e) =>
        e is HttpRequestException or TaskCanceledException or JsonException or XmlException or FormatException or InvalidOperationException or KeyNotFoundException;
}
