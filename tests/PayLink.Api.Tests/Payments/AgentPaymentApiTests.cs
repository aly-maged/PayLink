using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using PayLink.MockBillers;

namespace PayLink.Api.Tests.Payments;

/// <summary>FR-17: Agent pays on behalf of a customer and earns 40% commission on completion.</summary>
public class AgentPaymentApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Electricity = "00000000-0000-0000-0002-000000000001";
    private const string Water = "00000000-0000-0000-0002-000000000002";
    private const string TopUp = "00000000-0000-0000-0002-000000000003";
    private const string CallbackToken = "test-callback-token";

    private static readonly Lazy<string> Mocks = new(() =>
    {
        var app = MockBillerHost.Build(["--urls=http://127.0.0.1:0", "--SlowSeconds=3", "--Logging:LogLevel:Default=Error", $"--ElectroCo:SigningSecret={TestApp.ElectroCoSecret}"]);
        app.StartAsync().GetAwaiter().GetResult();
        return app.Urls.First();
    });

    private readonly HttpClient _client;

    public AgentPaymentApiTests(WebApplicationFactory<Program> factory) =>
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

    private async Task<(Guid AgentId, Guid AgentWalletId)> CreateAgentAsync()
    {
        var email = $"agent-{Guid.NewGuid():N}@paylink.test";
        var create = new HttpRequestMessage(HttpMethod.Post, "/api/admin/staff")
        {
            Content = JsonContent.Create(new { fullName = "Test Agent", email, role = "AGENT", initialPassword = "Agent-Password-123" }),
        };
        TestApp.Authorize(create, TestApp.Admin);
        var created = await (await _client.SendAsync(create)).Content.ReadFromJsonAsync<JsonElement>();
        var agentId = created.GetProperty("staff").GetProperty("id").GetGuid();

        // Clear must_change_password so the agent can call API endpoints in tests.
        await using var source = NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);
        await using var cmd = source.CreateCommand("UPDATE users SET must_change_password = false WHERE id = @id");
        cmd.Parameters.AddWithValue("id", agentId);
        await cmd.ExecuteNonQueryAsync();

        await using var wCmd = source.CreateCommand("SELECT id FROM wallets WHERE user_id = @id");
        wCmd.Parameters.AddWithValue("id", agentId);
        var walletId = (Guid)(await wCmd.ExecuteScalarAsync())!;
        return (agentId, walletId);
    }

    private async Task<(Guid UserId, Guid WalletId)> CustomerAsync(decimal balance)
    {
        var (user, wallet, _) = await TestApp.RegisterCustomerAsync(_client);
        if (balance > 0) await TestApp.TopUpAsync(_client, user, wallet, balance);
        return (user, wallet);
    }

    private Task<HttpResponseMessage> AgentPayAsync(Guid agentId, Guid customerId, string service, string number, decimal amount, string? key = null)
    {
        var field = service == Electricity ? "meter_number" : service == Water ? "account_number" : "phone_number";
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/agent/payments")
        {
            Content = JsonContent.Create(new
            {
                customerId,
                serviceId = service,
                amount,
                inputs = new Dictionary<string, string> { [field] = number },
            }),
        };
        TestApp.Authorize(request, agentId);
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return _client.SendAsync(request);
    }

    [RequiresDatabaseFact]
    public async Task AgentPay_Completed_DebitsCustomerAndCredits40PercentCommissionOnce()
    {
        var (agentId, agentWallet) = await CreateAgentAsync();
        var (customerId, customerWallet) = await CustomerAsync(1000m);

        var key = Guid.NewGuid().ToString();
        var res1 = await AgentPayAsync(agentId, customerId, Electricity, "123456", 350m, key);
        var res2 = await AgentPayAsync(agentId, customerId, Electricity, "123456", 350m, key);

        Assert.Equal(HttpStatusCode.Created, res1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);

        var p1 = await res1.Content.ReadFromJsonAsync<JsonElement>();
        var p2 = await res2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("COMPLETED", p1.GetProperty("status").GetString());
        Assert.Equal(agentId, p1.GetProperty("agentId").GetGuid());
        Assert.Equal(1.00m, p1.GetProperty("commission").GetDecimal());
        Assert.Equal(p1.GetProperty("id").GetGuid(), p2.GetProperty("id").GetGuid());

        // Customer debited 352.50; agent credited 1.00 commission (40% of 2.50 fee).
        var custBal = await TestApp.WalletAsync(_client, TestApp.Support, customerWallet);
        Assert.Equal(647.50m, custBal.GetProperty("availableBalance").GetDecimal());
        Assert.Equal(0m, custBal.GetProperty("heldBalance").GetDecimal());

        var agentBal = await TestApp.WalletAsync(_client, TestApp.Support, agentWallet);
        Assert.Equal(1.00m, agentBal.GetProperty("availableBalance").GetDecimal());

        // Agent can read own payment and list agent payments.
        var listReq = new HttpRequestMessage(HttpMethod.Get, "/api/agent/payments");
        TestApp.Authorize(listReq, agentId);
        var listRes = await _client.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var list = await listRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(list.EnumerateArray());
    }

    [RequiresDatabaseFact]
    public async Task AgentPay_FailedOrUnknown_CreditsNoCommission()
    {
        var (agentId, agentWallet) = await CreateAgentAsync();
        var (customerId, customerWallet) = await CustomerAsync(1000m);

        // AquaCo refuses numbers ending in 000 -> REFUNDED
        var refused = await (await AgentPayAsync(agentId, customerId, Water, "123000", 350m)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("REFUNDED", refused.GetProperty("status").GetString());

        // ElectroCo times out on numbers ending in 999 -> UNKNOWN
        var unknown = await (await AgentPayAsync(agentId, customerId, Electricity, "123999", 350m)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("UNKNOWN", unknown.GetProperty("status").GetString());

        var agentBal = await TestApp.WalletAsync(_client, TestApp.Support, agentWallet);
        Assert.Equal(0m, agentBal.GetProperty("availableBalance").GetDecimal());

        // Customer got full 350+2.50 refunded for AquaCo, and 352.50 held for ElectroCo UNKNOWN.
        var custBal = await TestApp.WalletAsync(_client, TestApp.Support, customerWallet);
        Assert.Equal(647.50m, custBal.GetProperty("availableBalance").GetDecimal());
        Assert.Equal(352.50m, custBal.GetProperty("heldBalance").GetDecimal());
    }

    [RequiresDatabaseFact]
    public async Task AgentPay_DuplicateCallback_CreditsCommissionOnlyOnce()
    {
        var (agentId, agentWallet) = await CreateAgentAsync();
        var (customerId, _) = await CustomerAsync(500m);

        var payment = await (await AgentPayAsync(agentId, customerId, TopUp, "01012345678", 100m)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("SENT_TO_BILLER", payment.GetProperty("status").GetString());

        var agentBefore = await TestApp.WalletAsync(_client, TestApp.Support, agentWallet);
        Assert.Equal(0m, agentBefore.GetProperty("availableBalance").GetDecimal());

        async Task SendCallbackAsync()
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/callbacks/topupnet")
            { Content = JsonContent.Create(new { reference = payment.GetProperty("reference").GetString(), status = "success" }) };
            req.Headers.Add("X-Callback-Token", CallbackToken);
            (await _client.SendAsync(req)).EnsureSuccessStatusCode();
        }

        await SendCallbackAsync();
        await SendCallbackAsync();

        // 1.5% of 100 = 1.50 fee; 40% of 1.50 = 0.60 commission credited once.
        var agentAfter = await TestApp.WalletAsync(_client, TestApp.Support, agentWallet);
        Assert.Equal(0.60m, agentAfter.GetProperty("availableBalance").GetDecimal());
    }

    [RequiresDatabaseFact]
    public async Task AgentPay_RequiresAgentRole_AndRejectsSameKeyDifferentCustomer()
    {
        var (customerId, _) = await CustomerAsync(500m);
        var (otherCustomerId, _) = await CustomerAsync(500m);
        var (agentId, _) = await CreateAgentAsync();

        // Customer cannot call /api/agent/payments.
        var forbidden = await AgentPayAsync(customerId, otherCustomerId, Electricity, "123456", 350m);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // Same idempotency key with different customer is a 409 Conflict.
        var key = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.Created, (await AgentPayAsync(agentId, customerId, Electricity, "123456", 350m, key)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await AgentPayAsync(agentId, otherCustomerId, Electricity, "123456", 350m, key)).StatusCode);
    }
}
