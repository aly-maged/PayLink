using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using PayLink.MockBillers;

namespace PayLink.Api.Tests.Audit;

/// <summary>FR-28 (Admin Daily Statistics) and Admin Audit Log Viewing tests.</summary>
public class AdminReportingApiTests : IClassFixture<WebApplicationFactory<Program>>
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

    public AdminReportingApiTests(WebApplicationFactory<Program> factory) =>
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

    private async Task<Guid> CreateActiveAgentAsync()
    {
        var email = $"rep-agent-{Guid.NewGuid():N}@paylink.test";
        var res = await SendAsync(HttpMethod.Post, "/api/admin/staff", TestApp.Admin,
            new { fullName = "Report Agent", email, role = "AGENT", initialPassword = "Agent-Password-123" });
        res.EnsureSuccessStatusCode();
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("staff").GetProperty("id").GetGuid();

        await using var source = NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);
        await using var cmd = source.CreateCommand("UPDATE users SET must_change_password = false WHERE id = @id");
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    [RequiresDatabaseFact]
    public async Task ReportingAndAuditEndpoints_RequireAdminRole()
    {
        var (customer, _, _) = await TestApp.RegisterCustomerAsync(_client);

        foreach (var path in new[] { "/api/admin/stats/daily", "/api/admin/audit-logs" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, path, null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, path, customer)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, path, TestApp.Support)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, path, TestApp.Agent)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, path, TestApp.Admin)).StatusCode);
        }
    }

    [RequiresDatabaseFact]
    public async Task DailyStats_EmptyDay_ReturnsZeros_AndInvalidDateIsBadRequest()
    {
        var emptyRes = await SendAsync(HttpMethod.Get, "/api/admin/stats/daily?date=2020-01-01", TestApp.Admin);
        Assert.Equal(HttpStatusCode.OK, emptyRes.StatusCode);
        var stats = await emptyRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0L, stats.GetProperty("completedCount").GetInt64());
        Assert.Equal(0m, stats.GetProperty("totalPaymentsAmount").GetDecimal());
        Assert.Equal(0m, stats.GetProperty("feesEarned").GetDecimal());
        Assert.Equal(0m, stats.GetProperty("commissionsPaid").GetDecimal());
        Assert.Equal(0L, stats.GetProperty("failedCount").GetInt64());

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, "/api/admin/stats/daily?date=not-a-date", TestApp.Admin)).StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task DailyStats_MatchesLedgerTotals_AndTracksFailuresPerBiller()
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo")).DateTime);

        var beforeRes = await SendAsync(HttpMethod.Get, $"/api/admin/stats/daily?date={today:yyyy-MM-dd}", TestApp.Admin);
        beforeRes.EnsureSuccessStatusCode();
        var before = await beforeRes.Content.ReadFromJsonAsync<JsonElement>();

        var agentId = await CreateActiveAgentAsync();
        var (customerId, walletId, _) = await TestApp.RegisterCustomerAsync(_client);
        await TestApp.TopUpAsync(_client, customerId, walletId, 2000m);

        // 1. Agent-assisted completed ElectroCo payment (350 bill + 2.50 fee -> 1.00 commission).
        var agentPay = new HttpRequestMessage(HttpMethod.Post, "/api/agent/payments")
        {
            Content = JsonContent.Create(new
            {
                customerId,
                serviceId = Electricity,
                amount = 350m,
                inputs = new Dictionary<string, string> { ["meter_number"] = "123456" },
            }),
        };
        TestApp.Authorize(agentPay, agentId);
        agentPay.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, (await _client.SendAsync(agentPay)).StatusCode);

        // 2. Failed AquaCo payment (000 refused -> FAILED -> REFUNDED).
        var failPay = new HttpRequestMessage(HttpMethod.Post, "/api/payments")
        {
            Content = JsonContent.Create(new
            {
                serviceId = Water,
                amount = 350m,
                inputs = new Dictionary<string, string> { ["account_number"] = "123000" },
            }),
        };
        TestApp.Authorize(failPay, customerId);
        failPay.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, (await _client.SendAsync(failPay)).StatusCode);

        var afterRes = await SendAsync(HttpMethod.Get, $"/api/admin/stats/daily?date={today:yyyy-MM-dd}", TestApp.Admin);
        afterRes.EnsureSuccessStatusCode();
        var after = await afterRes.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(before.GetProperty("completedCount").GetInt64() + 1, after.GetProperty("completedCount").GetInt64());
        Assert.Equal(before.GetProperty("totalPaymentsAmount").GetDecimal() + 350.00m, after.GetProperty("totalPaymentsAmount").GetDecimal());
        Assert.Equal(before.GetProperty("feesEarned").GetDecimal() + 2.50m, after.GetProperty("feesEarned").GetDecimal());
        Assert.Equal(before.GetProperty("commissionsPaid").GetDecimal() + 1.00m, after.GetProperty("commissionsPaid").GetDecimal());
        Assert.Equal(before.GetProperty("failedCount").GetInt64() + 1, after.GetProperty("failedCount").GetInt64());

        // Verify per-biller failures and ledger consistency directly against PostgreSQL ledger_entries.
        var aquaBefore = before.GetProperty("byBiller").EnumerateArray().Single(b => b.GetProperty("billerCode").GetString() == "AQUACO");
        var aquaAfter = after.GetProperty("byBiller").EnumerateArray().Single(b => b.GetProperty("billerCode").GetString() == "AQUACO");
        Assert.Equal(aquaBefore.GetProperty("failedCount").GetInt64() + 1, aquaAfter.GetProperty("failedCount").GetInt64());

        await using var source = NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);
        await using var cmd = source.CreateCommand("""
            SELECT
                COALESCE(SUM(le.amount) FILTER (WHERE le.wallet_id = (SELECT id FROM wallets WHERE user_id IS NULL) AND le.type = 'CAPTURE'), 0),
                COALESCE(SUM(le.amount) FILTER (WHERE le.type = 'COMMISSION'), 0)
            FROM ledger_entries le
            WHERE (le.created_at AT TIME ZONE 'Africa/Cairo')::date = @date
            """);
        cmd.Parameters.AddWithValue("date", today);
        await using var r = await cmd.ExecuteReaderAsync();
        await r.ReadAsync();
        Assert.Equal(r.GetDecimal(0), after.GetProperty("feesEarned").GetDecimal());
        Assert.Equal(r.GetDecimal(1), after.GetProperty("commissionsPaid").GetDecimal());
    }

    [RequiresDatabaseFact]
    public async Task AuditLogs_FilterAndPaginate_ReturnsMatchingRecords()
    {
        var (customerId, _, _) = await TestApp.RegisterCustomerAsync(_client);

        // Filter by entityId and action for the newly registered customer.
        var res = await SendAsync(HttpMethod.Get,
            $"/api/admin/audit-logs?action=CUSTOMER_REGISTERED&entityType=User&entityId={customerId}", TestApp.Admin);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var page = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1L, page.GetProperty("totalCount").GetInt64());
        var item = page.GetProperty("items")[0];
        Assert.Equal("CUSTOMER_REGISTERED", item.GetProperty("action").GetString());
        Assert.Equal(customerId, item.GetProperty("entityId").GetGuid());
        Assert.Equal("Test Customer", item.GetProperty("actorName").GetString());

        // Invalid date range rejected.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SendAsync(HttpMethod.Get, "/api/admin/audit-logs?from=2026-12-20&to=2026-12-10", TestApp.Admin)).StatusCode);
    }
}
