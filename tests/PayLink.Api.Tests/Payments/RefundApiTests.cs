using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using PayLink.MockBillers;

namespace PayLink.Api.Tests.Payments;

/// <summary>FR-27: Customer refund requests on COMPLETED payments and support approval/rejection.</summary>
public class RefundApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Electricity = "00000000-0000-0000-0002-000000000001";
    private const string Water = "00000000-0000-0000-0002-000000000002";

    private static readonly Lazy<string> Mocks = new(() =>
    {
        var app = MockBillerHost.Build(["--urls=http://127.0.0.1:0", "--SlowSeconds=3", "--Logging:LogLevel:Default=Error", $"--ElectroCo:SigningSecret={TestApp.ElectroCoSecret}"]);
        app.StartAsync().GetAwaiter().GetResult();
        return app.Urls.First();
    });

    private readonly HttpClient _client;

    public RefundApiTests(WebApplicationFactory<Program> factory) =>
        _client = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Workers:Enabled", "false");
            TestApp.ApplyAuthSettings(builder);
            builder.UseSetting("ConnectionStrings:PayLink", RequiresDatabaseFactAttribute.ConnectionString ?? "");
            builder.UseSetting("Billers:ElectroCo:BaseUrl", Mocks.Value + "/electroco/");
            builder.UseSetting("Billers:ElectroCo:SigningSecret", TestApp.ElectroCoSecret);
            builder.UseSetting("Billers:AquaCo:BaseUrl", Mocks.Value + "/aquaco/");
            builder.UseSetting("Billers:TimeoutSeconds", "1");
        }).CreateClient();

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, Guid? actor, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (actor is { } id) TestApp.Authorize(req, id);
        if (body is not null) req.Content = JsonContent.Create(body);
        return _client.SendAsync(req);
    }

    private async Task<(Guid UserId, Guid WalletId)> CustomerWithCompletedPaymentAsync(string number = "123456")
    {
        var (userId, walletId, _) = await TestApp.RegisterCustomerAsync(_client);
        await TestApp.TopUpAsync(_client, userId, walletId, 1000m);
        return (userId, walletId);
    }

    private async Task<Guid> PayCompletedAsync(Guid customerId, string service = Electricity, string number = "123456")
    {
        var field = service == Water ? "account_number" : "meter_number";
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/payments")
        {
            Content = JsonContent.Create(new { serviceId = service, amount = 350m, inputs = new Dictionary<string, string> { [field] = number } }),
        };
        TestApp.Authorize(req, customerId);
        req.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var res = await _client.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("id").GetGuid();
    }

    [RequiresDatabaseFact]
    public async Task RefundRequest_AndSupportApproval_CreditsWallet_Audits_Notifies_AndPreventsDuplicates()
    {
        var (customer, wallet) = await CustomerWithCompletedPaymentAsync();
        var (otherCustomer, _) = await CustomerWithCompletedPaymentAsync();
        var paymentId = await PayCompletedAsync(customer);

        // Other customer cannot request refund for someone else's payment.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, $"/api/payments/{paymentId}/refund-requests", otherCustomer,
            new { reason = "not mine" })).StatusCode);

        // Customer requests refund with reason.
        var createRes = await SendAsync(HttpMethod.Post, $"/api/payments/{paymentId}/refund-requests", customer,
            new { reason = "Wrong meter number" });
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var refund = await createRes.Content.ReadFromJsonAsync<JsonElement>();
        var refundId = refund.GetProperty("id").GetGuid();
        Assert.Equal("PENDING", refund.GetProperty("status").GetString());
        Assert.Equal(352.50m, refund.GetProperty("amount").GetDecimal());

        // Duplicate pending refund request is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, $"/api/payments/{paymentId}/refund-requests", customer,
            new { reason = "Duplicate" })).StatusCode);

        // Customer cannot approve their own refund; support can list & approve.
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/support/refund-requests/{refundId}/approve", customer,
            new { reason = "self" })).StatusCode);

        var listRes = await SendAsync(HttpMethod.Get, "/api/support/refund-requests?status=PENDING", TestApp.Support);
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var pending = (await listRes.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        Assert.Contains(pending, r => r.GetProperty("id").GetGuid() == refundId);

        var approveRes = await SendAsync(HttpMethod.Post, $"/api/support/refund-requests/{refundId}/approve", TestApp.Support,
            new { reason = "Verified with biller" });
        Assert.Equal(HttpStatusCode.OK, approveRes.StatusCode);
        var approved = await approveRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("APPROVED", approved.GetProperty("status").GetString());

        // Full 352.50 returned to customer's wallet; payment stays COMPLETED (D-01).
        var bal = await TestApp.WalletAsync(_client, TestApp.Support, wallet);
        Assert.Equal(1000.00m, bal.GetProperty("availableBalance").GetDecimal());

        await using var source = NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);
        await using (var statusCmd = source.CreateCommand("SELECT status FROM payments WHERE id = @id"))
        {
            statusCmd.Parameters.AddWithValue("id", paymentId);
            Assert.Equal("COMPLETED", (string)(await statusCmd.ExecuteScalarAsync())!);
        }

        // Second approval or second refund request after approval is refused (Scenario 5).
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, $"/api/support/refund-requests/{refundId}/approve", TestApp.Support,
            new { reason = "twice" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, $"/api/payments/{paymentId}/refund-requests", customer,
            new { reason = "again" })).StatusCode);

        // Audit coverage and notification queued.
        await using (var auditCmd = source.CreateCommand("SELECT count(*) FROM audit_logs WHERE entity_id = @id AND action IN ('REFUND_REQUESTED','REFUND_APPROVED')"))
        {
            auditCmd.Parameters.AddWithValue("id", refundId);
            Assert.Equal(2L, (long)(await auditCmd.ExecuteScalarAsync())!);
        }
        await using (var notifCmd = source.CreateCommand("SELECT count(*) FROM notifications WHERE payment_id = @id AND template_code = 'REFUND_APPROVED'"))
        {
            notifCmd.Parameters.AddWithValue("id", paymentId);
            Assert.Equal(2L, (long)(await notifCmd.ExecuteScalarAsync())!); // SMS + PUSH
        }
    }

    [RequiresDatabaseFact]
    public async Task RefundRequest_Declined_MovesNoMoney_AndNotifiesCustomer()
    {
        var (customer, wallet) = await CustomerWithCompletedPaymentAsync();
        var paymentId = await PayCompletedAsync(customer);

        var createRes = await SendAsync(HttpMethod.Post, $"/api/payments/{paymentId}/refund-requests", customer,
            new { reason = "Changed my mind" });
        var refundId = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var rejectRes = await SendAsync(HttpMethod.Post, $"/api/support/refund-requests/{refundId}/reject", TestApp.Support,
            new { reason = "Service already delivered" });
        Assert.Equal(HttpStatusCode.OK, rejectRes.StatusCode);
        Assert.Equal("DECLINED", (await rejectRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

        var bal = await TestApp.WalletAsync(_client, TestApp.Support, wallet);
        Assert.Equal(647.50m, bal.GetProperty("availableBalance").GetDecimal());

        await using var source = NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);
        await using var notifCmd = source.CreateCommand("SELECT count(*) FROM notifications WHERE payment_id = @id AND template_code = 'REFUND_DECLINED'");
        notifCmd.Parameters.AddWithValue("id", paymentId);
        Assert.Equal(2L, (long)(await notifCmd.ExecuteScalarAsync())!);
    }

    [RequiresDatabaseFact]
    public async Task RefundRequest_ForUnknownOrFailedPayment_IsRefused()
    {
        var (customer, _) = await CustomerWithCompletedPaymentAsync();

        // Unknown payment (999 times out)
        var unknownId = await PayCompletedAsync(customer, Electricity, "123999");
        var resUnknown = await SendAsync(HttpMethod.Post, $"/api/payments/{unknownId}/refund-requests", customer,
            new { reason = "too slow" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, resUnknown.StatusCode);

        // Refunded/Failed payment (000 refused by AquaCo)
        var failedId = await PayCompletedAsync(customer, Water, "123000");
        var resFailed = await SendAsync(HttpMethod.Post, $"/api/payments/{failedId}/refund-requests", customer,
            new { reason = "failed" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, resFailed.StatusCode);
    }
}
