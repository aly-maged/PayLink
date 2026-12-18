using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace PayLink.Api.Tests.Auth;

/// <summary>Authentication, roles, staff management, verification levels and wallet isolation against the real API and database.</summary>
public class AuthApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Electricity = TestApp.Electricity;
    private readonly HttpClient _client;

    public AuthApiTests(WebApplicationFactory<Program> factory) => _client = TestApp.Create(factory).CreateClient();

    // ---------- helpers ----------

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? bearer = null, object? body = null, string? key = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    private async Task<JsonElement> LoginOkAsync(string email, string password)
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<string> ScalarStringAsync(string sql, Guid id)
    {
        await using var source = NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);
        await using var command = source.CreateCommand(sql);
        command.Parameters.AddWithValue("id", id);
        return (await command.ExecuteScalarAsync())?.ToString() ?? "";
    }

    private async Task<(Guid Id, string Email, string Password, string Token)> NewStaffAsync(string role, string? password = "Initial-pass-1")
    {
        var email = $"staff{Guid.NewGuid():N}@paylink.test";
        var created = await SendAsync(HttpMethod.Post, "/api/admin/staff", TestApp.Token(TestApp.Admin),
            new { fullName = "New " + role, email, role, initialPassword = password });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var json = await JsonAsync(created);
        var temporary = password ?? json.GetProperty("temporaryPassword").GetString()!;
        var login = await LoginOkAsync(email, temporary);
        return (json.GetProperty("staff").GetProperty("id").GetGuid(), email, temporary, login.GetProperty("accessToken").GetString()!);
    }

    // ---------- registration (FR-1) ----------

    [RequiresDatabaseFact]
    public async Task Register_CreatesBasicCustomer_WithHashedPassword_AndNoHashInResponses()
    {
        var (user, wallet, email) = await TestApp.RegisterCustomerAsync(_client);
        var login = await LoginOkAsync(email, "Customer-pass-1");
        var me = await SendAsync(HttpMethod.Get, "/api/auth/me", login.GetProperty("accessToken").GetString());
        var raw = await me.Content.ReadAsStringAsync();
        var profile = JsonDocument.Parse(raw).RootElement;

        Assert.Equal("CUSTOMER", profile.GetProperty("role").GetString());
        Assert.Equal("BASIC", profile.GetProperty("verificationLevel").GetString());
        Assert.Equal(wallet, profile.GetProperty("walletId").GetGuid());
        Assert.DoesNotContain("hash", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Customer-pass-1", raw);

        var stored = await ScalarStringAsync("SELECT password_hash FROM users WHERE id = @id", user);
        Assert.StartsWith("pbkdf2-sha256$", stored);
        Assert.DoesNotContain("Customer-pass-1", stored);
        Assert.Equal("BASIC", await ScalarStringAsync("SELECT verification_level FROM users WHERE id = @id", user));
    }

    [RequiresDatabaseFact]
    public async Task Register_CannotChooseRoleOrLevel()
    {
        var email = $"sneaky{Guid.NewGuid():N}@example.com";
        var response = await _client.PostAsJsonAsync("/api/auth/register",
            new { email, password = "Customer-pass-1", fullName = "Sneaky", role = "ADMIN", verificationLevel = "VERIFIED" });
        var json = await JsonAsync(response);
        Assert.Equal("CUSTOMER", json.GetProperty("role").GetString());
        Assert.Equal("BASIC", json.GetProperty("verificationLevel").GetString());
        Assert.Equal("CUSTOMER", await ScalarStringAsync("SELECT role FROM users WHERE id = @id", json.GetProperty("userId").GetGuid()));
    }

    [RequiresDatabaseFact]
    public async Task Register_DuplicateEmail_IsConflict_CaseInsensitively()
    {
        var (_, _, email) = await TestApp.RegisterCustomerAsync(_client);
        var again = await _client.PostAsJsonAsync("/api/auth/register", new { email = email.ToUpperInvariant(), password = "Customer-pass-1", fullName = "Dup" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task Register_InvalidEmailOrWeakPassword_IsBadRequest()
    {
        foreach (var (email, password) in new[] { ("not-an-email", "Customer-pass-1"), ("", "Customer-pass-1"), ("a@b.com", "short1"), ("a@b.com", "onlyletterspassword") })
        {
            var response = await _client.PostAsJsonAsync("/api/auth/register", new { email, password, fullName = "X" });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    // ---------- login, lockout, logout ----------

    [RequiresDatabaseFact]
    public async Task Login_WrongPasswordAndUnknownEmail_GiveTheSameGenericError()
    {
        var (_, _, email) = await TestApp.RegisterCustomerAsync(_client);
        var wrong = await _client.PostAsJsonAsync("/api/auth/login", new { email, password = "Wrong-pass-123" });
        var unknown = await _client.PostAsJsonAsync("/api/auth/login", new { email = "nobody@example.com", password = "Wrong-pass-123" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal((await JsonAsync(wrong)).GetProperty("error").GetString(), (await JsonAsync(unknown)).GetProperty("error").GetString());
    }

    [RequiresDatabaseFact]
    public async Task Login_FiveFailures_LockTheAccount_EvenForTheCorrectPassword()
    {
        var (user, _, email) = await TestApp.RegisterCustomerAsync(_client);
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/auth/login", new { email, password = "Wrong-pass-123" })).StatusCode);

        var locked = await _client.PostAsJsonAsync("/api/auth/login", new { email, password = "Customer-pass-1" });
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.Equal("1", await ScalarStringAsync("SELECT count(*) FROM audit_logs WHERE entity_id = @id AND action = 'ACCOUNT_LOCKED_OUT'", user));
    }

    [RequiresDatabaseFact]
    public async Task Logout_InvalidatesTheToken()
    {
        var (_, _, email) = await TestApp.RegisterCustomerAsync(_client);
        var token = (await LoginOkAsync(email, "Customer-pass-1")).GetProperty("accessToken").GetString();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/auth/me", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Post, "/api/auth/logout", token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/auth/me", token)).StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task ProtectedEndpoints_WithoutAValidToken_Return401()
    {
        var wallet = Guid.NewGuid();
        var calls = new (HttpMethod, string)[]
        {
            (HttpMethod.Get, "/api/auth/me"), (HttpMethod.Get, "/api/me/wallet"), (HttpMethod.Get, $"/api/wallets/{wallet}"),
            (HttpMethod.Get, $"/api/wallets/{wallet}/ledger"), (HttpMethod.Post, $"/api/wallets/{wallet}/top-ups"),
            (HttpMethod.Post, "/api/payments"), (HttpMethod.Post, "/api/bills/inquiry"), (HttpMethod.Get, "/api/admin/staff"),
            (HttpMethod.Get, "/api/admin/customers"), (HttpMethod.Get, "/api/support/payments/PL-1"),
        };
        foreach (var (method, url) in calls)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(method, url)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(method, url, "not.a.token")).StatusCode);
        }
    }

    // ---------- customer data isolation and top-ups ----------

    [RequiresDatabaseFact]
    public async Task Customer_CannotReadOrTopUpAnotherCustomersWallet()
    {
        var (_, victimWallet, _) = await TestApp.RegisterCustomerAsync(_client);
        var (attacker, _, _) = await TestApp.RegisterCustomerAsync(_client);
        var token = TestApp.Token(attacker);

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/wallets/{victimWallet}", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/wallets/{victimWallet}/ledger", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await TestApp.TopUpAsync(_client, attacker, victimWallet, 100m)).StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task Customer_CannotUseAgentCash_AndAgentCashUsesTheAuthenticatedAgent()
    {
        var (user, wallet, _) = await TestApp.RegisterCustomerAsync(_client);
        var cash = await SendAsync(HttpMethod.Post, $"/api/wallets/{wallet}/top-ups", TestApp.Token(user), new { amount = 50m, method = "AGENT_CASH", agentId = TestApp.Agent });
        Assert.Equal(HttpStatusCode.Forbidden, cash.StatusCode);

        // The agent id in the body is ignored: a different agent id in the body cannot be impersonated.
        var byAgent = await SendAsync(HttpMethod.Post, $"/api/wallets/{wallet}/top-ups", TestApp.Token(TestApp.Agent),
            new { amount = 50m, method = "AGENT_CASH", agentId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.OK, byAgent.StatusCode);
        Assert.Equal(TestApp.Agent.ToString(), await ScalarStringAsync(
            "SELECT who FROM audit_logs WHERE entity_id = @id AND action = 'WALLET_TOP_UP' ORDER BY \"when\" DESC LIMIT 1", wallet));
    }

    [RequiresDatabaseFact]
    public async Task Customer_TopUp_ShowsInLedger_AndIsAudited()
    {
        var (user, wallet, _) = await TestApp.RegisterCustomerAsync(_client);
        Assert.Equal(HttpStatusCode.OK, (await TestApp.TopUpAsync(_client, user, wallet, 250.50m)).StatusCode);

        var ledger = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/wallets/{wallet}/ledger", TestApp.Token(user)));
        Assert.Equal("TOP_UP", ledger[0].GetProperty("type").GetString());
        var mine = await JsonAsync(await SendAsync(HttpMethod.Get, "/api/me/wallet", TestApp.Token(user)));
        Assert.Equal(250.50m, mine.GetProperty("availableBalance").GetDecimal());
        Assert.Equal("1", await ScalarStringAsync("SELECT count(*) FROM audit_logs WHERE entity_id = @id AND action = 'WALLET_TOP_UP'", wallet));
    }

    // ---------- roles and staff management ----------

    [RequiresDatabaseFact]
    public async Task SupportAndCustomer_CannotAccessAdminFunctions()
    {
        var (customer, _, _) = await TestApp.RegisterCustomerAsync(_client);
        var body = new { fullName = "Evil", email = $"evil{Guid.NewGuid():N}@x.test", role = "ADMIN", initialPassword = "Initial-pass-1" };
        foreach (var actor in new[] { TestApp.Support, customer, TestApp.Agent })
        {
            var token = TestApp.Token(actor);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, "/api/admin/staff", token, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/admin/staff", token)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, $"/api/admin/customers/{customer}/verification", token, new { level = "VERIFIED", reason = "x" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, "/api/admin/billers", token, new { code = "X", name = "X", adapterKey = "x" })).StatusCode);
        }
    }

    [RequiresDatabaseFact]
    public async Task Customer_CannotCallSupportEndpoints()
    {
        var (customer, _, _) = await TestApp.RegisterCustomerAsync(_client);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/support/payments/PL-1", TestApp.Token(customer))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/support/accounts/{customer}/block", TestApp.Token(customer))).StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task Admin_CreatesSupport_WhoMustChangeTheTemporaryPassword_ThenCanWork()
    {
        var email = $"support{Guid.NewGuid():N}@paylink.test";
        var created = await SendAsync(HttpMethod.Post, "/api/admin/staff", TestApp.Token(TestApp.Admin), new { fullName = "Sam Support", email, role = "SUPPORT" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var json = await JsonAsync(created);
        var staffId = json.GetProperty("staff").GetProperty("id").GetGuid();
        var temporary = json.GetProperty("temporaryPassword").GetString()!;

        // Never stored or audited in clear text.
        Assert.DoesNotContain(temporary, await ScalarStringAsync("SELECT password_hash FROM users WHERE id = @id", staffId));
        Assert.DoesNotContain(temporary, await ScalarStringAsync("SELECT string_agg(why, ' ') FROM audit_logs WHERE entity_id = @id", staffId));
        Assert.Equal("1", await ScalarStringAsync("SELECT count(*) FROM audit_logs WHERE entity_id = @id AND action = 'STAFF_CREATED'", staffId));

        var login = await LoginOkAsync(email, temporary);
        Assert.True(login.GetProperty("mustChangePassword").GetBoolean());
        var temporaryToken = login.GetProperty("accessToken").GetString();
        var blocked = await SendAsync(HttpMethod.Get, "/api/admin/customers", temporaryToken);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);            // password change comes first

        var changed = await SendAsync(HttpMethod.Post, "/api/auth/change-password", temporaryToken, new { currentPassword = temporary, newPassword = "Brand-new-pass-9" });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var freshToken = (await JsonAsync(changed)).GetProperty("accessToken").GetString();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/admin/customers", freshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/auth/me", temporaryToken)).StatusCode);   // old token revoked
        await LoginOkAsync(email, "Brand-new-pass-9");
    }

    [RequiresDatabaseFact]
    public async Task Admin_CanCreateAnotherAdmin_WhoCanThenCreateStaff()
    {
        var admin = await NewStaffAsync("ADMIN");
        var changed = await SendAsync(HttpMethod.Post, "/api/auth/change-password", admin.Token, new { currentPassword = admin.Password, newPassword = "Admin-new-pass-9" });
        var token = (await JsonAsync(changed)).GetProperty("accessToken").GetString();

        var email = $"s{Guid.NewGuid():N}@paylink.test";
        var support = await SendAsync(HttpMethod.Post, "/api/admin/staff", token, new { fullName = "Made by new admin", email, role = "SUPPORT", initialPassword = "Initial-pass-1" });
        Assert.Equal(HttpStatusCode.Created, support.StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task StaffCreation_RejectsCustomerRoleUnknownRoleAndDuplicateEmail()
    {
        var token = TestApp.Token(TestApp.Admin);
        foreach (var role in new[] { "CUSTOMER", "ROOT", "" })
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/admin/staff", token,
                new { fullName = "X", email = $"x{Guid.NewGuid():N}@paylink.test", role, initialPassword = "Initial-pass-1" })).StatusCode);

        var staff = await NewStaffAsync("SUPPORT");
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, "/api/admin/staff", token,
            new { fullName = "Dup", email = staff.Email, role = "SUPPORT", initialPassword = "Initial-pass-1" })).StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task DisablingStaff_BlocksLoginAndRevokesTokens_AndIsAudited()
    {
        var staff = await NewStaffAsync("SUPPORT");
        var disable = await SendAsync(HttpMethod.Put, $"/api/admin/staff/{staff.Id}", TestApp.Token(TestApp.Admin), new { status = "DISABLED", reason = "left the company" });
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/auth/me", staff.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/auth/login", new { email = staff.Email, password = staff.Password })).StatusCode);
        Assert.Equal("1", await ScalarStringAsync("SELECT count(*) FROM audit_logs WHERE entity_id = @id AND action = 'STAFF_DISABLED'", staff.Id));

        var missingReason = await SendAsync(HttpMethod.Put, $"/api/admin/staff/{staff.Id}", TestApp.Token(TestApp.Admin), new { role = "ADMIN" });
        Assert.Equal(HttpStatusCode.BadRequest, missingReason.StatusCode);
    }

    // ---------- verification (FR-2) and limits (FR-18) ----------

    [RequiresDatabaseFact]
    public async Task Verification_CustomerCanOnlyRequest_AdminDecides_AndEveryChangeIsAudited()
    {
        var (user, _, _) = await TestApp.RegisterCustomerAsync(_client);
        var token = TestApp.Token(user);

        // A level supplied in the request body is ignored.
        var request = await SendAsync(HttpMethod.Post, "/api/me/verification-requests", token, new { note = "ID uploaded", level = "VERIFIED" });
        Assert.Equal(HttpStatusCode.Created, request.StatusCode);
        Assert.Equal("BASIC", await ScalarStringAsync("SELECT verification_level FROM users WHERE id = @id", user));
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, "/api/me/verification-requests", token, new { note = "again" })).StatusCode);

        var requestId = (await JsonAsync(request)).GetProperty("id").GetGuid();
        var adminToken = TestApp.Token(TestApp.Admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/admin/verification-requests/{requestId}/approve", token, new { reason = "me" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, $"/api/admin/verification-requests/{requestId}/approve", adminToken, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Post, $"/api/admin/verification-requests/{requestId}/approve", adminToken, new { reason = "documents checked" })).StatusCode);

        Assert.Equal("VERIFIED", await ScalarStringAsync("SELECT verification_level FROM users WHERE id = @id", user));
        Assert.Equal("1", await ScalarStringAsync("SELECT count(*) FROM audit_logs WHERE entity_id = @id AND action = 'VERIFICATION_LEVEL_CHANGED'", user));
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, $"/api/admin/verification-requests/{requestId}/approve", adminToken, new { reason = "twice" })).StatusCode);

        var back = await SendAsync(HttpMethod.Put, $"/api/admin/customers/{user}/verification", adminToken, new { level = "BASIC", reason = "review" });
        Assert.Equal(HttpStatusCode.NoContent, back.StatusCode);
        Assert.Equal("BASIC", await ScalarStringAsync("SELECT verification_level FROM users WHERE id = @id", user));
    }

    [RequiresDatabaseFact]
    public async Task DailyLimit_BasicIs5000_VerifiedIs30000()
    {
        var (user, wallet, _) = await TestApp.RegisterCustomerAsync(_client);
        await TestApp.TopUpAsync(_client, user, wallet, 20_000m);

        async Task<string> PayAsync(decimal amount)
        {
            // D-16: the payment must equal the bill, so each attempt gets its own meter whose bill is exactly this amount.
            var meter = TestApp.UniqueNumber();
            await TestApp.SetBillAsync(TestApp.MockUrl, meter, amount);
            var response = await SendAsync(HttpMethod.Post, "/api/payments", TestApp.Token(user),
                new { serviceId = Electricity, amount, inputs = new Dictionary<string, string> { ["meter_number"] = meter } }, Guid.NewGuid().ToString());
            return (await JsonAsync(response)).GetProperty("status").GetString()!;
        }

        Assert.Equal("COMPLETED", await PayAsync(3000m));          // 3,000 of 5,000
        Assert.Equal("REJECTED", await PayAsync(2500m));           // 5,500 > Basic limit
        Assert.Equal("COMPLETED", await PayAsync(2000m));          // exactly 5,000 is allowed
        Assert.Equal("REJECTED", await PayAsync(5m));              // one more pound over

        var upgrade = await SendAsync(HttpMethod.Put, $"/api/admin/customers/{user}/verification", TestApp.Token(TestApp.Admin), new { level = "VERIFIED", reason = "KYC passed" });
        Assert.Equal(HttpStatusCode.NoContent, upgrade.StatusCode);

        Assert.Equal("COMPLETED", await PayAsync(5000m));          // 10,000 total, allowed once Verified
    }
}
