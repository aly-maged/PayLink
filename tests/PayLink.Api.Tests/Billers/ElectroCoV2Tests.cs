using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.Billers;
using PayLink.MockBillers;

namespace PayLink.Api.Tests.Billers;

/// <summary>
/// ElectroCo API v2: field mapping, EGP/piaster conversion, request signing, the signed mock, and the adapter against it.
/// None of these need PostgreSQL. The API-level payment tests (PaymentApiTests, ReliabilityTests) also run through v2.
/// </summary>
public class ElectroCoV2Tests
{
    private const string Secret = "test-only-electroco-signing-secret";
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

    // ---- helpers -------------------------------------------------------------------------------------------------

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed record Captured(HttpMethod Method, Uri Uri, string Body, HttpRequestHeaders Headers);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Captured(request.Method, request.RequestUri!, body, request.Headers));
            return respond(request);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static IConfiguration Config(string? secret) =>
        new ConfigurationBuilder().AddInMemoryCollection(
            secret is null ? [] : new Dictionary<string, string?> { ["Billers:ElectroCo:SigningSecret"] = secret }).Build();

    private static ElectroCoAdapter Adapter(HttpMessageHandler handler, string? secret = Secret, string baseUrl = "http://electroco.test/electroco/", TimeSpan? timeout = null) =>
        new(new HttpClient(handler) { BaseAddress = new Uri(baseUrl), Timeout = timeout ?? TimeSpan.FromSeconds(10) },
            NullLogger<ElectroCoAdapter>.Instance, Config(secret))
        { Clock = new FixedClock(Now) };

    private static BillerPayment Payment(decimal amount, string meter = "123456", string reference = "PL-1") =>
        new(reference, new Dictionary<string, string> { ["meter_number"] = meter }, amount);

    private const string Settled = """{"response_code":"00","transaction_status":"SETTLED","decline_reason":"","merchant_reference":"PL-1"}""";

    // ---- 2-4. EGP -> piasters ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("5.00", 500L)]
    [InlineData("10.50", 1_050L)]
    [InlineData("350.00", 35_000L)]
    [InlineData("352.50", 35_250L)]
    [InlineData("0.01", 1L)]
    [InlineData("0", 0L)]
    [InlineData("5", 500L)]
    [InlineData("5.000", 500L)]
    public void ToPiasters_IsExact(string egp, long expected) =>
        Assert.Equal(expected, ElectroCoMoney.ToPiasters(decimal.Parse(egp, CultureInfo.InvariantCulture)));

    // ---- 5. piasters -> EGP --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(500L, "5.00")]
    [InlineData(1_050L, "10.50")]
    [InlineData(35_000L, "350.00")]
    [InlineData(35_250L, "352.50")]
    [InlineData(1L, "0.01")]
    public void FromPiasters_IsExactWithTwoDecimals(long piasters, string expected) =>
        Assert.Equal(expected, ElectroCoMoney.FromPiasters(piasters).ToString(CultureInfo.InvariantCulture));

    [Fact]
    public void Conversion_RoundTripsEveryPiasterInARange()
    {
        for (long p = 0; p <= 200_000; p++)
            Assert.Equal(p, ElectroCoMoney.ToPiasters(ElectroCoMoney.FromPiasters(p)));
    }

    [Fact]
    public void ToPiasters_RejectsInvalidPrecisionNegativeAndOverflow()
    {
        Assert.Throws<ArgumentException>(() => ElectroCoMoney.ToPiasters(1.005m));
        Assert.Throws<ArgumentException>(() => ElectroCoMoney.ToPiasters(0.001m));
        Assert.Throws<ArgumentOutOfRangeException>(() => ElectroCoMoney.ToPiasters(-0.01m));
        Assert.Throws<ArgumentOutOfRangeException>(() => ElectroCoMoney.ToPiasters(decimal.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => ElectroCoMoney.ToPiasters(92_233_720_368_547_758.08m));
        // The largest amount that still fits in an Int64 of piasters.
        Assert.Equal(long.MaxValue, ElectroCoMoney.ToPiasters(92_233_720_368_547_758.07m));
    }

    [Fact]
    public void FromPiasters_RejectsNegative() =>
        Assert.Throws<FormatException>(() => ElectroCoMoney.FromPiasters(-1));

    // ---- 6. signature generation ---------------------------------------------------------------------------------

    [Fact]
    public void Signature_MatchesAnIndependentlyComputedHmac()
    {
        // Vectors computed with Python hmac/hashlib, not with this code.
        var body = Encoding.UTF8.GetBytes("""{"a":1}""");
        Assert.Equal("b3c0da4fc0e1fbf4c7e71b15d4ea4a49c7b1765f6fb7ad9841525cb3c1db0fbf",
            ElectroCoRequestSigner.Sign("test-secret", "POST", "/electroco/v2/payments", "", 1_700_000_000, body));
        Assert.Equal("9806b8a60975e631a1c5f68c358313873c3de508be097c5a348d0d91565c83ae",
            ElectroCoRequestSigner.Sign("test-secret", "get", "/electroco/v2/payments/PL-1", "", 1_700_000_000, []));
    }

    [Fact]
    public void Signature_ChangesWhenAnyPartChanges()
    {
        byte[] body = [1, 2, 3];
        var baseline = ElectroCoRequestSigner.Sign("s", "POST", "/p", "", 1, body);
        Assert.NotEqual(baseline, ElectroCoRequestSigner.Sign("t", "POST", "/p", "", 1, body));
        Assert.NotEqual(baseline, ElectroCoRequestSigner.Sign("s", "GET", "/p", "", 1, body));
        Assert.NotEqual(baseline, ElectroCoRequestSigner.Sign("s", "POST", "/q", "", 1, body));
        Assert.NotEqual(baseline, ElectroCoRequestSigner.Sign("s", "POST", "/p", "?x=1", 1, body));
        Assert.NotEqual(baseline, ElectroCoRequestSigner.Sign("s", "POST", "/p", "", 2, body));
        Assert.NotEqual(baseline, ElectroCoRequestSigner.Sign("s", "POST", "/p", "", 1, [1, 2, 4]));
    }

    // ---- 1, 11, 12. v2 field mapping, adapter level --------------------------------------------------------------

    [Fact]
    public async Task Inquiry_UsesV2Fields_IsSigned_AndConvertsPiastersToEgp()
    {
        var handler = new StubHandler(_ => Json("""{"response_code":"00","amount_due_piasters":35000}"""));
        var due = await Adapter(handler).InquireAsync(new Dictionary<string, string> { ["meter_number"] = "123456" }, CancellationToken.None);

        Assert.Equal(350.00m, due);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/electroco/v2/inquiries", request.Uri.AbsolutePath);
        Assert.Equal("""{"subscriber_meter_id":"123456"}""", request.Body);

        var timestamp = request.Headers.GetValues(ElectroCoRequestSigner.TimestampHeader).Single();
        Assert.Equal("1700000000", timestamp);
        Assert.Equal(
            ElectroCoRequestSigner.Sign(Secret, "POST", "/electroco/v2/inquiries", "", 1_700_000_000, Encoding.UTF8.GetBytes(request.Body)),
            request.Headers.GetValues(ElectroCoRequestSigner.SignatureHeader).Single());
    }

    [Theory]
    [InlineData("5.00", 500L)]
    [InlineData("10.50", 1_050L)]
    [InlineData("350.00", 35_000L)]
    [InlineData("352.50", 35_250L)]
    public async Task Payment_SendsIntegerPiasters_UnderV2FieldNames(string egp, long piasters)
    {
        var handler = new StubHandler(_ => Json(Settled));
        var result = await Adapter(handler).PayAsync(Payment(decimal.Parse(egp, CultureInfo.InvariantCulture)), CancellationToken.None);

        Assert.Equal(BillerOutcome.Confirmed, result.Outcome);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/electroco/v2/payments", request.Uri.AbsolutePath);

        // The wire body has exactly the v2 names, and the amount is a JSON integer with no decimal point.
        Assert.Equal($$"""{"merchant_reference":"PL-1","subscriber_meter_id":"123456","amount_piasters":{{piasters}}}""", request.Body);
        using var json = JsonDocument.Parse(request.Body);
        Assert.Equal(["merchant_reference", "subscriber_meter_id", "amount_piasters"], json.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(piasters, json.RootElement.GetProperty("amount_piasters").GetInt64());
        Assert.DoesNotContain('.', json.RootElement.GetProperty("amount_piasters").GetRawText());
    }

    [Fact]
    public async Task Payment_Declined_IsRefusedWithTheReason()
    {
        var handler = new StubHandler(_ => Json("""{"response_code":"05","transaction_status":"DECLINED","decline_reason":"meter is closed","merchant_reference":"PL-1"}"""));
        var result = await Adapter(handler).PayAsync(Payment(100m), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal("ElectroCo refused: meter is closed", result.Message);
    }

    [Theory]
    [InlineData("SETTLED", "00", BillerOutcome.Confirmed)]
    [InlineData("DECLINED", "05", BillerOutcome.Refused)]
    [InlineData("DECLINED", "14", BillerOutcome.Refused)]
    [InlineData("NOT_FOUND", "25", BillerOutcome.NoAnswer)]
    public async Task StatusQuery_IsSignedGet_AndMapsStatus(string status, string code, BillerOutcome expected)
    {
        var handler = new StubHandler(_ => Json($$"""{"response_code":"{{code}}","transaction_status":"{{status}}","decline_reason":"x","merchant_reference":"PL-1"}"""));
        var result = await Adapter(handler).QueryAsync("PL-1", CancellationToken.None);

        Assert.Equal(expected, result.Outcome);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/electroco/v2/payments/PL-1", request.Uri.AbsolutePath);
        Assert.Equal(
            ElectroCoRequestSigner.Sign(Secret, "GET", "/electroco/v2/payments/PL-1", "", 1_700_000_000, []),
            request.Headers.GetValues(ElectroCoRequestSigner.SignatureHeader).Single());
    }

    // ---- invalid responses and error codes -----------------------------------------------------------------------

    [Theory]
    [InlineData("""{"response_code":"91","transaction_status":"SETTLED","decline_reason":""}""")] // code contradicts status
    [InlineData("""{"response_code":"00","transaction_status":"DECLINED","decline_reason":"x"}""")] // code contradicts status
    [InlineData("""{"response_code":"96","transaction_status":"SYSTEM_ERROR","decline_reason":""}""")]
    [InlineData("""{"response_code":"00","transaction_status":"PENDING","decline_reason":""}""")]
    [InlineData("""{"response_code":"00"}""")] // field missing
    [InlineData("""{"status":"paid","reason":""}""")] // the old v1 shape is not a v2 answer
    [InlineData("not json")]
    [InlineData("")]
    public async Task Payment_WithAnUnusableReply_IsNoAnswer_NeverRefused(string reply)
    {
        var handler = new StubHandler(_ => Json(reply));
        var result = await Adapter(handler).PayAsync(Payment(100m), CancellationToken.None);
        Assert.Equal(BillerOutcome.NoAnswer, result.Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task Payment_WithAnErrorStatus_IsNoAnswer(HttpStatusCode status)
    {
        var handler = new StubHandler(_ => Json("""{"response_code":"401"}""", status));
        Assert.Equal(BillerOutcome.NoAnswer, (await Adapter(handler).PayAsync(Payment(100m), CancellationToken.None)).Outcome);
        Assert.Equal(BillerOutcome.NoAnswer, (await Adapter(handler).QueryAsync("PL-1", CancellationToken.None)).Outcome);
        Assert.Null(await Adapter(handler).InquireAsync(new Dictionary<string, string> { ["meter_number"] = "1" }, CancellationToken.None));
    }

    [Theory]
    [InlineData("""{"response_code":"14","amount_due_piasters":35000}""")] // error code
    [InlineData("""{"response_code":"00","amount_due_piasters":350.5}""")] // not whole piasters
    [InlineData("""{"response_code":"00","amount_due_piasters":"35000"}""")] // a string, not a number
    [InlineData("""{"response_code":"00","amount_due_piasters":-100}""")] // negative
    [InlineData("""{"response_code":"00","amount_due_piasters":99999999999999999999}""")] // beyond Int64
    [InlineData("""{"response_code":"00"}""")]
    [InlineData("""{"amountDue":350.00}""")] // old v1 shape
    public async Task Inquiry_WithAnUnusableReply_GivesNoAmount(string reply)
    {
        var handler = new StubHandler(_ => Json(reply));
        Assert.Null(await Adapter(handler).InquireAsync(new Dictionary<string, string> { ["meter_number"] = "123456" }, CancellationToken.None));
    }

    [Fact]
    public async Task WithoutASigningSecret_NothingIsSent_AndTheAnswerIsNoAnswer()
    {
        var handler = new StubHandler(_ => Json(Settled));
        var adapter = Adapter(handler, secret: null);

        Assert.Equal(BillerOutcome.NoAnswer, (await adapter.PayAsync(Payment(100m), CancellationToken.None)).Outcome);
        Assert.Null(await adapter.InquireAsync(new Dictionary<string, string> { ["meter_number"] = "1" }, CancellationToken.None));
        Assert.Equal(BillerOutcome.NoAnswer, (await adapter.QueryAsync("PL-1", CancellationToken.None)).Outcome);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AnAmountThatCannotBePiasters_IsRefusedWithoutSending()
    {
        var handler = new StubHandler(_ => Json(Settled));
        var result = await Adapter(handler).PayAsync(Payment(1.005m), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Empty(handler.Requests);
    }

    // ---- the mock, hit directly: 7-10 ----------------------------------------------------------------------------

    private static readonly Lazy<string> Mock = new(() => StartMock(slowSeconds: 12, secret: Secret));

    private static string StartMock(int slowSeconds, string? secret)
    {
        var args = new List<string> { "--urls=http://127.0.0.1:0", $"--SlowSeconds={slowSeconds}", "--Logging:LogLevel:Default=Error" };
        if (secret is not null) args.Add($"--ElectroCo:SigningSecret={secret}");
        var app = MockBillerHost.Build([.. args]);
        app.StartAsync().GetAwaiter().GetResult();
        return app.Urls.First();
    }

    private static readonly HttpClient Raw = new();

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        string baseUrl, HttpMethod method, string path, string? body, Action<HttpRequestMessage, long, byte[]>? sign)
    {
        var bytes = body is null ? [] : Encoding.UTF8.GetBytes(body);
        using var request = new HttpRequestMessage(method, baseUrl + path);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        sign?.Invoke(request, Now.ToUnixTimeSeconds(), bytes);
        using var response = await Raw.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    /// <summary>Signs with the current time, as a real client would.</summary>
    private static Action<HttpRequestMessage, long, byte[]> SignedNow(string secret, string? signedPath = null, byte[]? signedBody = null, long? offsetSeconds = null) =>
        (request, _, bytes) =>
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (offsetSeconds ?? 0);
            var path = signedPath ?? request.RequestUri!.AbsolutePath;
            request.Headers.Add(ElectroCoRequestSigner.TimestampHeader, timestamp.ToString(CultureInfo.InvariantCulture));
            request.Headers.Add(ElectroCoRequestSigner.SignatureHeader,
                ElectroCoRequestSigner.Sign(secret, request.Method.Method, path, "", timestamp, signedBody ?? bytes));
        };

    private const string PayBody = """{"merchant_reference":"MOCK-1","subscriber_meter_id":"123456","amount_piasters":10000}""";

    [Fact]
    public async Task Mock_AcceptsAValidlySignedRequest()
    {
        var inquiry = await SendAsync(Mock.Value, HttpMethod.Post, "/electroco/v2/inquiries", """{"subscriber_meter_id":"123456"}""", SignedNow(Secret));
        Assert.Equal(HttpStatusCode.OK, inquiry.Status);
        Assert.Equal("00", inquiry.Body.GetProperty("response_code").GetString());
        Assert.Equal(35_000L, inquiry.Body.GetProperty("amount_due_piasters").GetInt64());

        var payment = await SendAsync(Mock.Value, HttpMethod.Post, "/electroco/v2/payments", PayBody, SignedNow(Secret));
        Assert.Equal(HttpStatusCode.OK, payment.Status);
        Assert.Equal("SETTLED", payment.Body.GetProperty("transaction_status").GetString());

        var status = await SendAsync(Mock.Value, HttpMethod.Get, "/electroco/v2/payments/MOCK-1", null, SignedNow(Secret));
        Assert.Equal(HttpStatusCode.OK, status.Status);
        Assert.Equal("SETTLED", status.Body.GetProperty("transaction_status").GetString());
    }

    [Fact]
    public async Task Mock_RejectsAMissingSignature()
    {
        var none = await SendAsync(Mock.Value, HttpMethod.Post, "/electroco/v2/payments", PayBody, null);
        Assert.Equal(HttpStatusCode.Unauthorized, none.Status);
        Assert.Equal("signature_missing", none.Body.GetProperty("message").GetString());

        var noTimestamp = await SendAsync(Mock.Value, HttpMethod.Post, "/electroco/v2/payments", PayBody,
            (request, _, _) => request.Headers.Add(ElectroCoRequestSigner.SignatureHeader, "00"));
        Assert.Equal(HttpStatusCode.Unauthorized, noTimestamp.Status);

        var getNone = await SendAsync(Mock.Value, HttpMethod.Get, "/electroco/v2/payments/MOCK-1", null, null);
        Assert.Equal(HttpStatusCode.Unauthorized, getNone.Status);
    }

    [Fact]
    public async Task Mock_RejectsAnInvalidSignature()
    {
        var wrongSecret = await SendAsync(Mock.Value, HttpMethod.Post, "/electroco/v2/payments", PayBody, SignedNow("some-other-secret"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongSecret.Status);
        Assert.Equal("signature_invalid", wrongSecret.Body.GetProperty("message").GetString());

        var garbage = await SendAsync(Mock.Value, HttpMethod.Post, "/electroco/v2/payments", PayBody, (request, _, _) =>
        {
            request.Headers.Add(ElectroCoRequestSigner.TimestampHeader, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
            request.Headers.Add(ElectroCoRequestSigner.SignatureHeader, "not-a-signature");
        });
        Assert.Equal(HttpStatusCode.Unauthorized, garbage.Status);
    }

    [Fact]
    public async Task Mock_RejectsATamperedRequest()
    {
        // Signed for 10000 piasters, sent as 1.
        var tampered = PayBody.Replace("10000", "1");
        var body = await SendAsync(Mock.Value, HttpMethod.Post, "/electroco/v2/payments", tampered,
            SignedNow(Secret, signedBody: Encoding.UTF8.GetBytes(PayBody)));
        Assert.Equal(HttpStatusCode.Unauthorized, body.Status);
        Assert.Equal("signature_invalid", body.Body.GetProperty("message").GetString());

        // Signed for one reference, sent to another.
        var path = await SendAsync(Mock.Value, HttpMethod.Get, "/electroco/v2/payments/MOCK-2", null,
            SignedNow(Secret, signedPath: "/electroco/v2/payments/MOCK-1"));
        Assert.Equal(HttpStatusCode.Unauthorized, path.Status);

        // A signature for a different method cannot be replayed on this one.
        var method = await SendAsync(Mock.Value, HttpMethod.Post, "/electroco/v2/payments", PayBody, (request, _, bytes) =>
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            request.Headers.Add(ElectroCoRequestSigner.TimestampHeader, timestamp.ToString(CultureInfo.InvariantCulture));
            request.Headers.Add(ElectroCoRequestSigner.SignatureHeader, ElectroCoRequestSigner.Sign(Secret, "GET", request.RequestUri!.AbsolutePath, "", timestamp, bytes));
        });
        Assert.Equal(HttpStatusCode.Unauthorized, method.Status);
    }

    [Theory]
    [InlineData(-600)]
    [InlineData(600)]
    public async Task Mock_RejectsAnExpiredOrFutureTimestamp_EvenWhenCorrectlySigned(long offsetSeconds)
    {
        var result = await SendAsync(Mock.Value, HttpMethod.Post, "/electroco/v2/payments", PayBody, SignedNow(Secret, offsetSeconds: offsetSeconds));
        Assert.Equal(HttpStatusCode.Unauthorized, result.Status);
        Assert.Equal("timestamp_expired", result.Body.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("""{"merchant_reference":"M","subscriber_meter_id":"1","amount_piasters":100.5}""")]
    [InlineData("""{"merchant_reference":"M","subscriber_meter_id":"1","amount_piasters":"10000"}""")]
    [InlineData("""{"merchant_reference":"M","subscriber_meter_id":"1","amount_piasters":0}""")]
    [InlineData("""{"merchant_reference":"M","subscriber_meter_id":"1","amount":100.00}""")] // v1 field name
    [InlineData("""{"reference":"M","meterNumber":"1","amount":100.00}""")] // the whole v1 body
    public async Task Mock_RejectsAmountsThatAreNotPositiveIntegerPiasters_AndV1Bodies(string body)
    {
        var result = await SendAsync(Mock.Value, HttpMethod.Post, "/electroco/v2/payments", body, SignedNow(Secret));
        Assert.Equal(HttpStatusCode.BadRequest, result.Status);
    }

    [Fact]
    public async Task Mock_NoLongerServesTheV1Routes()
    {
        var v1 = await SendAsync(Mock.Value, HttpMethod.Post, "/electroco/inquiry", """{"meterNumber":"1"}""", null);
        Assert.Equal(HttpStatusCode.NotFound, v1.Status);
    }

    [Fact]
    public async Task Mock_WithoutASecret_RefusesToServe()
    {
        var url = StartMock(slowSeconds: 1, secret: null);
        var result = await SendAsync(url, HttpMethod.Post, "/electroco/v2/inquiries", """{"subscriber_meter_id":"1"}""", SignedNow(Secret));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.Status);
    }

    // ---- adapter against the real mock: 7, 11, 12, 13 ------------------------------------------------------------

    private static ElectroCoAdapter RealAdapter(string mockUrl, string secret = Secret, TimeSpan? timeout = null) =>
        new(new HttpClient { BaseAddress = new Uri(mockUrl + "/electroco/"), Timeout = timeout ?? TimeSpan.FromSeconds(10) },
            NullLogger<ElectroCoAdapter>.Instance, Config(secret));

    [Fact]
    public async Task Adapter_AndMockAgreeOnTheContract_Inquiry()
    {
        var due = await RealAdapter(Mock.Value).InquireAsync(new Dictionary<string, string> { ["meter_number"] = "123456" }, CancellationToken.None);
        Assert.Equal(350.00m, due);
    }

    [Fact]
    public async Task Adapter_AndMockAgreeOnTheContract_PaymentAndRequery()
    {
        var adapter = RealAdapter(Mock.Value);

        Assert.Equal(BillerOutcome.Confirmed, (await adapter.PayAsync(Payment(352.50m, "123456", "REAL-OK"), CancellationToken.None)).Outcome);
        Assert.Equal(BillerOutcome.Confirmed, (await adapter.QueryAsync("REAL-OK", CancellationToken.None)).Outcome);

        var refused = await adapter.PayAsync(Payment(100m, "123000", "REAL-REFUSED"), CancellationToken.None);
        Assert.Equal(BillerOutcome.Refused, refused.Outcome);
        Assert.Equal("ElectroCo refused: meter is closed", refused.Message);
        Assert.Equal(BillerOutcome.Refused, (await adapter.QueryAsync("REAL-REFUSED", CancellationToken.None)).Outcome);

        Assert.Equal(BillerOutcome.NoAnswer, (await adapter.QueryAsync("NEVER-SENT", CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task Adapter_WithTheWrongSecret_IsRejectedByTheMock_AndNeverSeesARefusal()
    {
        var adapter = RealAdapter(Mock.Value, secret: "not-the-mock-secret");

        Assert.Null(await adapter.InquireAsync(new Dictionary<string, string> { ["meter_number"] = "123456" }, CancellationToken.None));
        Assert.Equal(BillerOutcome.NoAnswer, (await adapter.PayAsync(Payment(100m, "123456", "WRONG-SECRET"), CancellationToken.None)).Outcome);
        Assert.Equal(BillerOutcome.NoAnswer, (await adapter.QueryAsync("WRONG-SECRET", CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task Timeout_IsNoAnswer_ThenTheRequeryRecoversTheRealOutcome()
    {
        // A meter ending in 999 answers after 2 s; the adapter gives up after 1 s (as the API does with its biller timeout).
        var url = StartMock(slowSeconds: 2, secret: Secret);
        var adapter = RealAdapter(url, timeout: TimeSpan.FromSeconds(1));

        var paid = await adapter.PayAsync(Payment(100m, "123999", "SLOW-1"), CancellationToken.None);
        Assert.Equal(BillerOutcome.NoAnswer, paid.Outcome);

        // The mock took the payment; the signed status query finds it with the same reference.
        var requery = await adapter.QueryAsync("SLOW-1", CancellationToken.None);
        Assert.Equal(BillerOutcome.Confirmed, requery.Outcome);
    }
}
