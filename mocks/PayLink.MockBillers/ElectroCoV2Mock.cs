using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PayLink.MockBillers;

/// <summary>
/// Mock ElectroCo API v2 (a project-defined contract, see docs/electroco-v2.md). Every request must carry
/// X-ElectroCo-Timestamp and X-ElectroCo-Signature = hex HMAC-SHA256(secret, canonical request), see <see cref="Canonical"/>.
/// This file deliberately does not share code with the API project: it verifies the way ElectroCo would.
/// The secret comes from configuration key <c>ElectroCo:SigningSecret</c> (environment variable ElectroCo__SigningSecret).
/// </summary>
public static class ElectroCoV2Mock
{
    private const string TimestampHeader = "X-ElectroCo-Timestamp";
    private const string SignatureHeader = "X-ElectroCo-Signature";
    private const string Prefix = "/electroco/v2";

    public static void Map(WebApplication app, ConcurrentDictionary<string, string> decided, Func<string, Task> delayIfSlow, Func<string, decimal> billFor)
    {
        var secret = app.Configuration["ElectroCo:SigningSecret"];
        var skew = TimeSpan.FromSeconds(app.Configuration.GetValue("ElectroCo:MaxClockSkewSeconds", 300));

        app.MapPost($"{Prefix}/inquiries", async (HttpRequest request) =>
        {
            var (error, body) = await VerifyAsync(request, secret, skew);
            if (error is not null) return error;
            if (!TryString(body!, "subscriber_meter_id", out var meterId)) return BadRequest("subscriber_meter_id is required");

            return Results.Ok(new { response_code = "00", amount_due_piasters = (long)(billFor(meterId) * 100m) });
        });

        app.MapPost($"{Prefix}/payments", async (HttpRequest request) =>
        {
            var (error, body) = await VerifyAsync(request, secret, skew);
            if (error is not null) return error;
            if (!TryString(body!, "merchant_reference", out var reference) || !TryString(body!, "subscriber_meter_id", out var meter))
                return BadRequest("merchant_reference and subscriber_meter_id are required");
            // Piasters are whole numbers: 10000 is valid, 100.5 and "10000" are not.
            if (!body!.RootElement.TryGetProperty("amount_piasters", out var amount)
                || amount.ValueKind != JsonValueKind.Number || !amount.TryGetInt64(out var piasters) || piasters <= 0)
                return BadRequest("amount_piasters must be a positive integer");

            var refused = meter.EndsWith("000");
            decided[reference] = refused ? "refused" : "paid";
            await delayIfSlow(meter);
            return Results.Ok(Describe(reference, decided[reference]));
        });

        app.MapGet($"{Prefix}/payments/{{reference}}", async (string reference, HttpRequest request) =>
        {
            var (error, _) = await VerifyAsync(request, secret, skew);
            return error ?? Results.Ok(Describe(reference, decided.GetValueOrDefault(reference, "not_found")));
        });
    }

    private static object Describe(string reference, string decision) => decision switch
    {
        "paid" => new { response_code = "00", transaction_status = "SETTLED", decline_reason = "", merchant_reference = reference },
        "refused" => new { response_code = "05", transaction_status = "DECLINED", decline_reason = "meter is closed", merchant_reference = reference },
        _ => new { response_code = "25", transaction_status = "NOT_FOUND", decline_reason = "", merchant_reference = reference },
    };

    /// <summary>Checks timestamp and signature against the raw body bytes. On success returns the parsed body (null for GET).</summary>
    private static async Task<(IResult? Error, JsonDocument? Body)> VerifyAsync(HttpRequest request, string? secret, TimeSpan skew)
    {
        if (string.IsNullOrWhiteSpace(secret))
            return (Results.Json(new { response_code = "96", message = "mock ElectroCo has no ElectroCo:SigningSecret configured" }, statusCode: 503), null);

        var signature = request.Headers[SignatureHeader].ToString();
        if (signature.Length == 0) return (Unauthorized("signature_missing"), null);

        if (!long.TryParse(request.Headers[TimestampHeader], NumberStyles.None, CultureInfo.InvariantCulture, out var timestamp))
            return (Unauthorized("timestamp_invalid"), null);
        if (Math.Abs((DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(timestamp)).TotalSeconds) > skew.TotalSeconds)
            return (Unauthorized("timestamp_expired"), null);

        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer);
        var bytes = buffer.ToArray();

        var expected = Hmac(secret, Canonical(request.Method, request.Path.Value ?? "", request.QueryString.Value ?? "", timestamp, bytes));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature.ToLowerInvariant())))
            return (Unauthorized("signature_invalid"), null);

        if (bytes.Length == 0) return (null, null);
        try { return (null, JsonDocument.Parse(bytes)); }
        catch (JsonException) { return (BadRequest("body is not valid JSON"), null); }
    }

    private static string Canonical(string method, string path, string query, long timestamp, byte[] body) =>
        string.Join('\n', method.ToUpperInvariant(), path, query, timestamp.ToString(CultureInfo.InvariantCulture),
            Convert.ToHexStringLower(SHA256.HashData(body)));

    private static string Hmac(string secret, string canonical) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(canonical)));

    private static bool TryString(JsonDocument body, string name, out string value)
    {
        value = "";
        if (body.RootElement.ValueKind != JsonValueKind.Object
            || !body.RootElement.TryGetProperty(name, out var property)
            || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString())) return false;
        value = property.GetString()!;
        return true;
    }

    private static IResult Unauthorized(string message) => Results.Json(new { response_code = "401", message }, statusCode: 401);
    private static IResult BadRequest(string message) => Results.Json(new { response_code = "96", message }, statusCode: 400);
}
