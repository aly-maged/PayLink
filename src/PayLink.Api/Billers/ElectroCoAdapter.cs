using System.Net.Http.Json;
using System.Text.Json;

namespace PayLink.Api.Billers;

/// <summary>ElectroCo: REST and JSON. The v2 change request should only touch this file and its configuration.</summary>
public sealed class ElectroCoAdapter(HttpClient http, ILogger<ElectroCoAdapter> logger) : HttpBillerAdapter(http, logger)
{
    public override string Key => "electroco";

    protected override async Task<decimal?> InquireCoreAsync(IReadOnlyDictionary<string, string> inputs, CancellationToken ct)
    {
        var body = await PostAsync("inquiry", new { meterNumber = inputs["meter_number"] }, ct);
        return body.GetProperty("amountDue").GetDecimal();
    }

    protected override async Task<BillerResult> PayCoreAsync(BillerPayment payment, CancellationToken ct)
    {
        var body = await PostAsync("payments",
            new { reference = payment.Reference, meterNumber = payment.Inputs["meter_number"], amount = payment.Amount }, ct);
        return Read(body);
    }

    protected override async Task<BillerResult> QueryCoreAsync(string reference, CancellationToken ct)
    {
        using var response = await Http.GetAsync($"payments/{reference}", ct);
        response.EnsureSuccessStatusCode();
        return Read(await response.Content.ReadFromJsonAsync<JsonElement>(ct));
    }

    private static BillerResult Read(JsonElement body) =>
        body.GetProperty("status").GetString() switch
        {
            "paid" => new BillerResult(BillerOutcome.Confirmed),
            "refused" => new BillerResult(BillerOutcome.Refused, $"ElectroCo refused: {body.GetProperty("reason").GetString()}"),
            _ => new BillerResult(BillerOutcome.NoAnswer),
        };

    private async Task<JsonElement> PostAsync(string path, object body, CancellationToken ct)
    {
        using var response = await Http.PostAsJsonAsync(path, body, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }
}
