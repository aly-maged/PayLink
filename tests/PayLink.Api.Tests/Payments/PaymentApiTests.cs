using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using PayLink.MockBillers;

namespace PayLink.Api.Tests.Payments;

/// <summary>
/// The payment flow against the real API, real database and the real mock billers over HTTP.
/// Covers hard cases 1, 2, 3, 4 and 6 of brief section 2.7.
/// Mock switches: an input ending in 000 is refused, one ending in 999 answers slowly.
/// </summary>
public class PaymentApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Electricity = "00000000-0000-0000-0002-000000000001";
    private const string Water = "00000000-0000-0000-0002-000000000002";
    private const string TopUp = "00000000-0000-0000-0002-000000000003";
    private static readonly Guid Support = TestApp.Support;
    private const string CallbackToken = "test-callback-token";

    // One mock biller server for the whole class. It answers "slow" requests after 3 s; the API timeout is 1 s.
    private static readonly Lazy<string> Mocks = new(() =>
    {
        var app = MockBillerHost.Build(["--urls=http://127.0.0.1:0", "--SlowSeconds=3", "--Logging:LogLevel:Default=Error", $"--ElectroCo:SigningSecret={TestApp.ElectroCoSecret}"]);
        app.StartAsync().GetAwaiter().GetResult();
        return app.Urls.First();
    });

    private readonly HttpClient _client;

    public PaymentApiTests(WebApplicationFactory<Program> factory) =>
        _client = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Workers:Enabled", "false");
            TestApp.ApplyAuthSettings(builder);
            builder.UseSetting("ConnectionStrings:PayLink", RequiresDatabaseFactAttribute.ConnectionString ?? "");
            builder.UseSetting("Billers:ElectroCo:BaseUrl", Mocks.Value + "/electroco/");
            builder.UseSetting("Billers:ElectroCo:SigningSecret", TestApp.ElectroCoSecret);
            builder.UseSetting("Billers:AquaCo:BaseUrl", Mocks.Value + "/aquaco/");
            builder.UseSetting("Billers:TopUpNet:BaseUrl", Mocks.Value + "/topupnet/");
            builder.UseSetting("Billers:TopUpNet:CallbackToken", CallbackToken);
            builder.UseSetting("Billers:TimeoutSeconds", "1");
        }).CreateClient();

    private async Task<(Guid User, Guid Wallet)> CustomerAsync(decimal balance)
    {
        var (user, wallet, _) = await TestApp.RegisterCustomerAsync(_client);
        if (balance > 0) await TestApp.TopUpAsync(_client, user, wallet, balance);
        return (user, wallet);
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, Guid actor, object? body = null, string? key = null)
    {
        var request = new HttpRequestMessage(method, url);
        TestApp.Authorize(request, actor);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (body is not null) request.Content = JsonContent.Create(body);
        return _client.SendAsync(request);
    }

    private static string Url => Mocks.Value;

    private static object Bill(string service, string number, decimal amount)
    {
        var field = service == Electricity ? "meter_number" : service == Water ? "account_number" : "phone_number";
        return new { serviceId = service, amount, inputs = new Dictionary<string, string> { [field] = number } };
    }

    private Task<HttpResponseMessage> PayAsync(Guid user, string service, string number, decimal amount, string? key = null) =>
        SendAsync(HttpMethod.Post, "/api/payments", user, Bill(service, number, amount), key ?? Guid.NewGuid().ToString());

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private static string Status(JsonElement payment) => payment.GetProperty("status").GetString()!;

    private async Task AssertBalanceAsync(Guid wallet, decimal available, decimal held)
    {
        var balance = await TestApp.WalletAsync(_client, Support, wallet);
        Assert.Equal(available, balance.GetProperty("availableBalance").GetDecimal());
        Assert.Equal(held, balance.GetProperty("heldBalance").GetDecimal());
    }

    private static async Task<long> CountAsync(string sql, Guid id)
    {
        await using var source = NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);
        await using var command = source.CreateCommand(sql);
        command.Parameters.AddWithValue("id", id);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    [RequiresDatabaseFact]
    public async Task Inquiry_ShowsAmountFeeAndTotal()
    {
        var (user, _) = await CustomerAsync(0);
        var body = new { serviceId = Electricity, inputs = new Dictionary<string, string> { ["meter_number"] = "123456" } };

        var bill = await JsonAsync(await SendAsync(HttpMethod.Post, "/api/bills/inquiry", user, body));

        Assert.Equal(350.00m, bill.GetProperty("amount").GetDecimal());
        Assert.Equal(2.50m, bill.GetProperty("fee").GetDecimal());
        Assert.Equal(352.50m, bill.GetProperty("total").GetDecimal());
    }

    [RequiresDatabaseFact]
    public async Task Pay_HappyPath_ChargesTotal_WritesHistory_AndAuditsEveryLedgerEntry()
    {
        var (user, wallet) = await CustomerAsync(1000m);

        var response = await PayAsync(user, Electricity, "123456", 350m);
        var payment = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("COMPLETED", Status(payment));
        await AssertBalanceAsync(wallet, 647.50m, 0m);
        Assert.Equal(0L, await CountAsync("""
            SELECT count(*) FROM ledger_entries l WHERE l.wallet_id = @id
            AND NOT EXISTS (SELECT 1 FROM audit_logs a WHERE a.ledger_entry_id = l.id)
            """, wallet));
        var reference = payment.GetProperty("reference").GetString();
        var found = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/support/payments/{reference}", Support));
        var states = found.GetProperty("history").EnumerateArray().Select(e => e.GetProperty("toStatus").GetString()).ToList();
        Assert.Equal("INITIATED,FUNDS_HELD,SENT_TO_BILLER,COMPLETED", string.Join(",", states));
    }

    [RequiresDatabaseFact]
    public async Task HardCase1_SameRequestTwice_OnePaymentOneCharge()
    {
        var (user, wallet) = await CustomerAsync(1000m);
        var key = Guid.NewGuid().ToString();

        var responses = await Task.WhenAll(PayAsync(user, Electricity, "123456", 350m, key), PayAsync(user, Electricity, "123456", 350m, key));
        var third = await PayAsync(user, Electricity, "123456", 350m, key);

        var first = await JsonAsync(responses[0]);
        Assert.Equal(first.GetProperty("id").GetGuid(), (await JsonAsync(responses[1])).GetProperty("id").GetGuid());
        Assert.Equal(first.GetProperty("id").GetGuid(), (await JsonAsync(third)).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM payments WHERE customer_id = @id", user));
        await AssertBalanceAsync(wallet, 647.50m, 0m);
    }

    [RequiresDatabaseFact]
    public async Task SameKey_DifferentContent_IsConflict()
    {
        var (user, wallet) = await CustomerAsync(1000m);
        var key = Guid.NewGuid().ToString();
        await PayAsync(user, Electricity, "123456", 350m, key);

        var response = await PayAsync(user, Electricity, "123456", 351m, key);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await AssertBalanceAsync(wallet, 647.50m, 0m);
    }

    [RequiresDatabaseFact]
    public async Task MissingIdempotencyKey_IsBadRequest()
    {
        var (user, _) = await CustomerAsync(100m);
        var response = await SendAsync(HttpMethod.Post, "/api/payments", user, Bill(Electricity, "123456", 50m));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task HardCase2_SlowBiller_PaymentIsUnknown_AndMoneyStaysHeld()
    {
        var (user, wallet) = await CustomerAsync(1000m);

        var payment = await JsonAsync(await PayAsync(user, Electricity, "123999", 350m));

        Assert.Equal("UNKNOWN", Status(payment));
        Assert.Contains("being processed", payment.GetProperty("message").GetString());
        await AssertBalanceAsync(wallet, 647.50m, 352.50m);
    }

    // ---- D-16: for ElectroCo and AquaCo the payment must equal the inquired bill --------------------------------

    [RequiresDatabaseTheory]
    [InlineData(Electricity, 100.00)]    // below the bill
    [InlineData(Electricity, 350.01)]    // above the bill
    [InlineData(Water, 349.99)]
    [InlineData(Water, 500.00)]
    public async Task D16_AmountDifferentFromTheBill_IsRejected_AndMovesNoMoney(string service, double amount)
    {
        var (user, wallet) = await CustomerAsync(1000m);

        var response = await PayAsync(user, service, "123456", (decimal)amount);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("350.00", (await JsonAsync(response)).GetProperty("error").GetString());
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM payments WHERE customer_id = @id", user));
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM idempotency_records WHERE requester_id = @id", user));
        await AssertBalanceAsync(wallet, 1000m, 0m);
    }

    [RequiresDatabaseFact]
    public async Task D16_AMismatchDoesNotUseUpTheIdempotencyKey_SoTheCorrectedRequestCanBeSent()
    {
        var (user, wallet) = await CustomerAsync(1000m);
        var key = Guid.NewGuid().ToString();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PayAsync(user, Electricity, "123456", 100m, key)).StatusCode);
        var corrected = await PayAsync(user, Electricity, "123456", 350m, key);

        Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);
        Assert.Equal("COMPLETED", Status(await JsonAsync(corrected)));
        await AssertBalanceAsync(wallet, 647.50m, 0m);
    }

    [RequiresDatabaseTheory]
    [InlineData(Electricity, "meter_number")]
    [InlineData(Water, "account_number")]
    public async Task D16_ABillOfAnotherSize_IsPaidInFull(string service, string field)
    {
        var (user, wallet) = await CustomerAsync(2000m);
        var number = TestApp.UniqueNumber();
        await TestApp.SetBillAsync(Url, number, 1234.56m);

        var inquiry = await JsonAsync(await SendAsync(HttpMethod.Post, "/api/bills/inquiry", user,
            new { serviceId = service, inputs = new Dictionary<string, string> { [field] = number } }));
        Assert.Equal(1234.56m, inquiry.GetProperty("amount").GetDecimal());

        var payment = await JsonAsync(await PayAsync(user, service, number, 1234.56m));

        Assert.Equal("COMPLETED", Status(payment));
        await AssertBalanceAsync(wallet, 2000m - 1234.56m - 2.50m, 0m);
    }

    [RequiresDatabaseFact]
    public async Task D16_ReplayOfAnEarlierPayment_ReturnsTheOriginal_EvenIfTheBillChangedSince()
    {
        var (user, wallet) = await CustomerAsync(2000m);
        var number = TestApp.UniqueNumber();
        var key = Guid.NewGuid().ToString();
        var first = await JsonAsync(await PayAsync(user, Electricity, number, 350m, key));
        await TestApp.SetBillAsync(Url, number, 400m);

        var replay = await PayAsync(user, Electricity, number, 350m, key);

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(first.GetProperty("id").GetGuid(), (await JsonAsync(replay)).GetProperty("id").GetGuid());
        await AssertBalanceAsync(wallet, 1647.50m, 0m);
    }

    [RequiresDatabaseFact]
    public async Task D16_TopUp_HasNoBill_SoTheCustomerChoosesTheAmount()
    {
        var (user, wallet) = await CustomerAsync(500m);

        var payment = await JsonAsync(await PayAsync(user, TopUp, "01012345678", 123.45m));

        Assert.Equal("SENT_TO_BILLER", Status(payment));
        await AssertBalanceAsync(wallet, 500m - 123.45m - 1.85m, 125.30m); // fee 1.5% of 123.45 = 1.85 (half-up)
    }

    [RequiresDatabaseFact]
    public async Task HardCase3_AquaCoRefuses_HoldIsReleased()
    {
        var (user, wallet) = await CustomerAsync(1000m);

        var payment = await JsonAsync(await PayAsync(user, Water, "123000", 350m));

        // FAILED then immediately REFUNDED, as in the brief's transition table, with a failure SMS queued.
        Assert.Equal("REFUNDED", Status(payment));
        Assert.Contains("AquaCo", payment.GetProperty("failureReason").GetString());
        await AssertBalanceAsync(wallet, 1000m, 0m);
        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM notifications WHERE payment_id = @id AND channel = 'SMS' AND template_code = 'PAYMENT_FAILED'",
            payment.GetProperty("id").GetGuid()));
    }

    [RequiresDatabaseFact]
    public async Task HardCase4_TwoSimultaneousPayments_BalanceCoversOne()
    {
        var (user, wallet) = await CustomerAsync(400m);

        var responses = await Task.WhenAll(PayAsync(user, Electricity, "123456", 350m), PayAsync(user, Electricity, "654321", 350m));

        var states = new[] { Status(await JsonAsync(responses[0])), Status(await JsonAsync(responses[1])) }.Order();
        Assert.Equal("COMPLETED,REJECTED", string.Join(",", states));
        await AssertBalanceAsync(wallet, 47.50m, 0m);
    }

    [RequiresDatabaseFact]
    public async Task AboveSinglePaymentLimit_IsRejected_WithReason()
    {
        var (user, wallet) = await CustomerAsync(20000m);

        // Mobile top-up has no bill inquiry, so the customer chooses the amount and the single-payment rule is what rejects it.
        var payment = await JsonAsync(await PayAsync(user, TopUp, "01012345678", 10000.01m));

        Assert.Equal("REJECTED", Status(payment));
        Assert.Contains("between", payment.GetProperty("failureReason").GetString());
        await AssertBalanceAsync(wallet, 20000m, 0m);
    }

    [RequiresDatabaseFact]
    public async Task HardCase6_DuplicateSuccessCallback_CompletesOnce()
    {
        var (user, wallet) = await CustomerAsync(200m);
        var payment = await JsonAsync(await PayAsync(user, TopUp, "01012345678", 100m));
        Assert.Equal("SENT_TO_BILLER", Status(payment));

        async Task<HttpResponseMessage> CallbackAsync()
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/callbacks/topupnet")
            { Content = JsonContent.Create(new { reference = payment.GetProperty("reference").GetString(), status = "success" }) };
            request.Headers.Add("X-Callback-Token", CallbackToken);
            return await _client.SendAsync(request);
        }

        Assert.Equal(HttpStatusCode.OK, (await CallbackAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CallbackAsync()).StatusCode);

        await AssertBalanceAsync(wallet, 98.50m, 0m);
        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM payment_events WHERE payment_id = @id AND event_type = 'IGNORED'", payment.GetProperty("id").GetGuid()));
    }

    [RequiresDatabaseFact]
    public async Task Callback_WithoutToken_IsUnauthorized()
    {
        var response = await _client.PostAsJsonAsync("/api/callbacks/topupnet", new { reference = "x", status = "success" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task SixthPaymentWithinAMinute_BlocksTheAccount_AndSupportCanUnblock()
    {
        var (user, _) = await CustomerAsync(3000m);
        for (var i = 0; i < 5; i++)
            Assert.Equal("COMPLETED", Status(await JsonAsync(await PayAsync(user, Electricity, "123456", 350m))));

        Assert.Equal("REJECTED", Status(await JsonAsync(await PayAsync(user, Electricity, "123456", 350m))));

        var unblock = await SendAsync(HttpMethod.Post, $"/api/support/accounts/{user}/unblock", Support);
        Assert.Equal(HttpStatusCode.NoContent, unblock.StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task Unblock_ResetsTheVelocityWindow_SoTheNextPaymentIsNotBlockedAgain()
    {
        var (user, _) = await CustomerAsync(3000m);
        for (var i = 0; i < 5; i++)
            await PayAsync(user, Electricity, "123456", 350m);
        Assert.Equal("REJECTED", Status(await JsonAsync(await PayAsync(user, Electricity, "123456", 350m))));

        await SendAsync(HttpMethod.Post, $"/api/support/accounts/{user}/unblock", Support);

        Assert.Equal("COMPLETED", Status(await JsonAsync(await PayAsync(user, Electricity, "123456", 350m))));
    }

    [RequiresDatabaseFact]
    public async Task Customer_CannotReadAnotherCustomersPayment()
    {
        var (owner, _) = await CustomerAsync(1000m);
        var (other, _) = await CustomerAsync(0);
        var payment = await JsonAsync(await PayAsync(owner, Electricity, "123456", 350m));

        var response = await SendAsync(HttpMethod.Get, $"/api/payments/{payment.GetProperty("id").GetGuid()}", other);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
