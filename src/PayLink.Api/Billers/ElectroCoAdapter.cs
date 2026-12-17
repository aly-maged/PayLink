using System.Net.Http.Headers;
using System.Text.Json;

namespace PayLink.Api.Billers;

/// <summary>
/// ElectroCo API v2: renamed fields, amounts in integer piasters, every request signed (HMAC-SHA256).
/// PayLink's own model (decimal EGP, <see cref="BillerResult"/>) is unchanged; this class is the only place that
/// knows the v2 contract. Configuration: <c>Billers:ElectroCo:BaseUrl</c> and <c>Billers:ElectroCo:SigningSecret</c>.
/// </summary>
public sealed class ElectroCoAdapter(HttpClient http, ILogger<ElectroCoAdapter> logger, IConfiguration configuration) : HttpBillerAdapter(http, logger)
{
    private const string Version = "v2/";

    /// <summary>Source of the signed timestamp. Tests replace it.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    public override string Key => "electroco";

    protected override async Task<decimal?> InquireCoreAsync(IReadOnlyDictionary<string, string> inputs, CancellationToken ct)
    {
        var body = await SendAsync(HttpMethod.Post, Version + "inquiries",
            new ElectroCoInquiryRequest(inputs["meter_number"]), ct);

        // Any code but 00 means ElectroCo did not give a bill amount.
        if (ReadString(body, "response_code") != ElectroCoV2.Ok)
            throw new InvalidOperationException($"ElectroCo inquiry answered response_code {ReadString(body, "response_code")}.");

        return ElectroCoMoney.FromPiasters(ReadPiasters(body, "amount_due_piasters"));
    }

    protected override async Task<BillerResult> PayCoreAsync(BillerPayment payment, CancellationToken ct)
    {
        long piasters;
        try { piasters = ElectroCoMoney.ToPiasters(payment.Amount); }
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            // Nothing was sent, so ElectroCo cannot have taken the money: a definite refusal, not NoAnswer.
            return new BillerResult(BillerOutcome.Refused, $"ElectroCo v2 cannot accept this amount: {e.Message}");
        }

        var body = await SendAsync(HttpMethod.Post, Version + "payments",
            new ElectroCoPaymentRequest(payment.Reference, payment.Inputs["meter_number"], piasters), ct);
        return Read(body);
    }

    protected override async Task<BillerResult> QueryCoreAsync(string reference, CancellationToken ct) =>
        Read(await SendAsync(HttpMethod.Get, Version + "payments/" + Uri.EscapeDataString(reference), null, ct));

    /// <summary>
    /// Only a code that agrees with the status is believed. Anything unknown, inconsistent or "not found" stays
    /// NoAnswer, because the money may have been taken.
    /// </summary>
    private static BillerResult Read(JsonElement body)
    {
        var code = ReadString(body, "response_code");
        return ReadString(body, "transaction_status") switch
        {
            ElectroCoV2.Settled when code == ElectroCoV2.Ok => new BillerResult(BillerOutcome.Confirmed),
            ElectroCoV2.Declined when code is ElectroCoV2.DeclinedClosedMeter or ElectroCoV2.DeclinedUnknownMeter =>
                new BillerResult(BillerOutcome.Refused, $"ElectroCo refused: {ReadString(body, "decline_reason")}"),
            _ => new BillerResult(BillerOutcome.NoAnswer),
        };
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string relativePath, object? payload, CancellationToken ct)
    {
        var secret = configuration["Billers:ElectroCo:SigningSecret"];
        if (string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("Billers:ElectroCo:SigningSecret is not configured; refusing to send an unsigned ElectroCo request.");

        var uri = new Uri(Http.BaseAddress ?? throw new InvalidOperationException("ElectroCo BaseUrl is not configured."), relativePath);
        var bytes = payload is null ? [] : JsonSerializer.SerializeToUtf8Bytes(payload, payload.GetType());
        var timestamp = Clock.GetUtcNow().ToUnixTimeSeconds();

        // Sign the decoded path and the exact bytes that are sent.
        var signature = ElectroCoRequestSigner.Sign(secret, method.Method, Uri.UnescapeDataString(uri.AbsolutePath), uri.Query, timestamp, bytes);

        using var request = new HttpRequestMessage(method, uri);
        if (payload is not null)
        {
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        request.Headers.Add(ElectroCoRequestSigner.TimestampHeader, timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.Add(ElectroCoRequestSigner.SignatureHeader, signature);

        using var response = await Http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<JsonElement>(response.Content, ct);
    }

    private static string? ReadString(JsonElement body, string name) =>
        body.GetProperty(name).ValueKind == JsonValueKind.Null ? null : body.GetProperty(name).GetString();

    /// <summary>Piasters must be a JSON integer: 35000 is accepted, 350.0 or "35000" are not.</summary>
    private static long ReadPiasters(JsonElement body, string name)
    {
        var value = body.GetProperty(name);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var piasters))
            throw new FormatException($"ElectroCo field {name} is not an integer number of piasters.");
        return piasters;
    }
}
