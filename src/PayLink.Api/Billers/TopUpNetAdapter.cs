using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PayLink.Api.Billers;

public sealed record TopUpNetCallback(string Reference, string Status);

/// <summary>TopUpNet: REST and JSON, asynchronous. It accepts first and calls back later.</summary>
public sealed class TopUpNetAdapter(HttpClient http, IConfiguration configuration, ILogger<TopUpNetAdapter> logger) : HttpBillerAdapter(http, logger)
{
    public override string Key => "topupnet";
    public override bool SupportsInquiry => false;

    protected override Task<decimal?> InquireCoreAsync(IReadOnlyDictionary<string, string> inputs, CancellationToken ct) =>
        Task.FromResult<decimal?>(null);

    protected override async Task<BillerResult> PayCoreAsync(BillerPayment payment, CancellationToken ct)
    {
        using var response = await Http.PostAsJsonAsync("topups",
            new { reference = payment.Reference, msisdn = payment.Inputs["phone_number"], amount = payment.Amount }, ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return new BillerResult(body.GetProperty("status").GetString() == "accepted" ? BillerOutcome.Pending : BillerOutcome.NoAnswer);
    }

    protected override async Task<BillerResult> QueryCoreAsync(string reference, CancellationToken ct)
    {
        using var response = await Http.GetAsync($"topups/{reference}", ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return ReadResult(new TopUpNetCallback(reference, body.GetProperty("status").GetString() ?? ""))
            ?? new BillerResult(BillerOutcome.NoAnswer);
    }

    /// <summary>A callback moves money, so it must carry the shared secret. With no secret configured, all are refused.</summary>
    public bool IsAuthentic(string? token)
    {
        var expected = configuration["Billers:TopUpNet:CallbackToken"];
        return !string.IsNullOrEmpty(expected) && token is not null
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(expected));
    }

    public static BillerResult? ReadResult(TopUpNetCallback callback) => callback.Status switch
    {
        "success" => new BillerResult(BillerOutcome.Confirmed),
        "failed" => new BillerResult(BillerOutcome.Refused, "TopUpNet reported that the top-up failed."),
        _ => null,
    };
}
