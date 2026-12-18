using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace PayLink.Api.Tests.Fees;

/// <summary>FR-24: Admin runtime configuration of fees, promotions, and transaction limits with audit logging.</summary>
public class AdminConfigApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Electricity = "00000000-0000-0000-0002-000000000001";
    private const string TopUp = "00000000-0000-0000-0002-000000000003";
    private static readonly Guid ElectroCoBiller = Guid.Parse("00000000-0000-0000-0001-000000000001");
    private static readonly Guid AquaCoBiller = Guid.Parse("00000000-0000-0000-0001-000000000002");

    private readonly HttpClient _client;

    public AdminConfigApiTests(WebApplicationFactory<Program> factory) =>
        _client = TestApp.Create(factory).CreateClient();

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, Guid? actor, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (actor is { } id) TestApp.Authorize(req, id);
        if (body is not null) req.Content = JsonContent.Create(body);
        return _client.SendAsync(req);
    }

    [RequiresDatabaseFact]
    public async Task ConfigEndpoints_RequireAdminRole()
    {
        var (customer, _, _) = await TestApp.RegisterCustomerAsync(_client);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/admin/config", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/admin/config", customer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/admin/config", TestApp.Support)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/admin/config", TestApp.Agent)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/admin/config", TestApp.Admin)).StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task UpdateFeeAndLimits_ValidatesInput_TakesEffectImmediately_AndWritesAudit()
    {
        var (customer, wallet, _) = await TestApp.RegisterCustomerAsync(_client);
        await TestApp.TopUpAsync(_client, customer, wallet, 1000m);

        // Validation checks
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, $"/api/admin/config/fees/{Electricity}", TestApp.Admin,
            new { strategy = "FIXED", fixedFee = -1m, reason = "invalid" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, "/api/admin/config/limits", TestApp.Admin,
            new { kind = "SINGLE_MIN", value = 20000m, reason = "above max" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, "/api/admin/config/limits", TestApp.Admin,
            new { kind = "DAILY", verificationLevel = "BASIC", value = 1000m, reason = "" })).StatusCode);

        try
        {
            // Change electricity fee from 2.50 to 4.00 and check inquiry uses new fee immediately.
            var feeRes = await SendAsync(HttpMethod.Put, $"/api/admin/config/fees/{Electricity}", TestApp.Admin,
                new { strategy = "FIXED", fixedFee = 4.00m, reason = "rate update" });
            Assert.Equal(HttpStatusCode.OK, feeRes.StatusCode);

            var inquiryRes = await SendAsync(HttpMethod.Post, "/api/bills/inquiry", customer,
                new { serviceId = Electricity, inputs = new Dictionary<string, string> { ["meter_number"] = "123456" } });
            var inquiry = await inquiryRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(4.00m, inquiry.GetProperty("fee").GetDecimal());
            Assert.Equal(354.00m, inquiry.GetProperty("total").GetDecimal());

            // Change BASIC daily limit from 5000 to 100, then verify a 350 payment is rejected.
            var limRes = await SendAsync(HttpMethod.Put, "/api/admin/config/limits", TestApp.Admin,
                new { kind = "DAILY", verificationLevel = "BASIC", value = 100.00m, reason = "temporary cap" });
            Assert.Equal(HttpStatusCode.OK, limRes.StatusCode);

            var payReq = new HttpRequestMessage(HttpMethod.Post, "/api/payments")
            {
                Content = JsonContent.Create(new
                {
                    serviceId = Electricity,
                    amount = 350m,
                    inputs = new Dictionary<string, string> { ["meter_number"] = "123456" },
                }),
            };
            TestApp.Authorize(payReq, customer);
            payReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            var pay = await (await _client.SendAsync(payReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("REJECTED", pay.GetProperty("status").GetString());
            Assert.Contains("100.00", pay.GetProperty("failureReason").GetString());

            // Verify audit logs contain old -> new values.
            await using var source = NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);
            await using var cmd = source.CreateCommand("""
                SELECT count(*) FROM audit_logs
                WHERE action IN ('FEE_RULE_UPDATED', 'LIMIT_SETTING_UPDATED')
                  AND (why LIKE '%2.50 -> FIXED 4.00%' OR why LIKE '%5000.00 -> 100.00%')
                """);
            Assert.True((long)(await cmd.ExecuteScalarAsync())! >= 2);
        }
        finally
        {
            // Restore seeded defaults so other test classes are unaffected.
            await SendAsync(HttpMethod.Put, $"/api/admin/config/fees/{Electricity}", TestApp.Admin,
                new { strategy = "FIXED", fixedFee = 2.50m, reason = "restore test default" });
            await SendAsync(HttpMethod.Put, "/api/admin/config/limits", TestApp.Admin,
                new { kind = "DAILY", verificationLevel = "BASIC", value = 5000.00m, reason = "restore test default" });
        }
    }

    [RequiresDatabaseFact]
    public async Task Promotions_MakeFeeZeroDuringWindow_RejectOverlap_AndUpdateDates()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
        Guid? promoId = null;
        try
        {
            var create = await SendAsync(HttpMethod.Post, "/api/admin/config/promotions", TestApp.Admin,
                new { billerId = ElectroCoBiller, startDate = today, endDate = today.AddDays(2), reason = "promo launch" });
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            var promo = await create.Content.ReadFromJsonAsync<JsonElement>();
            promoId = promo.GetProperty("id").GetGuid();

            // Overlapping promotion for another biller is rejected (one promotion at a time, D-14).
            var overlap = await SendAsync(HttpMethod.Post, "/api/admin/config/promotions", TestApp.Admin,
                new { billerId = AquaCoBiller, startDate = today.AddDays(1), endDate = today.AddDays(3), reason = "conflict" });
            Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);

            var (customer, _, _) = await TestApp.RegisterCustomerAsync(_client);
            var q1 = await (await SendAsync(HttpMethod.Post, "/api/bills/inquiry", customer,
                new { serviceId = Electricity, inputs = new Dictionary<string, string> { ["meter_number"] = "123456" } }))
                .Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(0.00m, q1.GetProperty("fee").GetDecimal());

            // Edit promotion dates into the future -> fee immediately reverts to normal today.
            var update = await SendAsync(HttpMethod.Put, $"/api/admin/config/promotions/{promoId}", TestApp.Admin,
                new { billerId = ElectroCoBiller, startDate = today.AddDays(5), endDate = today.AddDays(7), reason = "postponed" });
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);

            var q2 = await (await SendAsync(HttpMethod.Post, "/api/bills/inquiry", customer,
                new { serviceId = Electricity, inputs = new Dictionary<string, string> { ["meter_number"] = "123456" } }))
                .Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(2.50m, q2.GetProperty("fee").GetDecimal());
        }
        finally
        {
            if (promoId is { } id)
                await SendAsync(HttpMethod.Delete, $"/api/admin/config/promotions/{id}?reason=cleanup", TestApp.Admin);
        }
    }

    [RequiresDatabaseFact]
    public async Task UpdateFeeRule_PercentageValidation_Works()
    {
        var badPct = await SendAsync(HttpMethod.Put, $"/api/admin/config/fees/{TopUp}", TestApp.Admin,
            new { strategy = "PERCENTAGE", percentage = 1.5m, minimumFee = 1.00m, reason = "too high" });
        Assert.Equal(HttpStatusCode.BadRequest, badPct.StatusCode);
    }
}
