using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PayLink.Api.Notifications;
using PayLink.Api.Security;
using PayLink.MockBillers;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PayLink.Api.Tests;

public sealed class RecordingSender : INotificationSender
{
    public ConcurrentQueue<NotificationMessage> Sent { get; } = new();

    public Task SendAsync(NotificationMessage message, CancellationToken ct)
    {
        Sent.Enqueue(message);
        return Task.CompletedTask;
    }
}

/// <summary>The real API and database with mock billers. Periodic workers are always off.</summary>
public static class TestApp
{
    public const string Electricity = "00000000-0000-0000-0002-000000000001";
    public const string Water = "00000000-0000-0000-0002-000000000002";
    /// <summary>Signing secret shared by the mock ElectroCo v2 and the API in tests. Test-only value.</summary>
    public const string ElectroCoSecret = "test-only-electroco-signing-secret";
    /// <summary>JWT signing secret used by the API under test and by <see cref="Token"/>. Test-only value.</summary>
    public const string JwtSecret = "test-only-jwt-signing-secret-0123456789-abcdef";
    public const string StaffPassword = "Test-staff-pass-1";
    public static readonly Guid Admin = Guid.Parse("00000000-0000-0000-0000-00000000b001");
    public static readonly Guid Support = Guid.Parse("00000000-0000-0000-0000-00000000b002");
    public static readonly Guid Agent = Guid.Parse("00000000-0000-0000-0000-00000000b003");

    /// <summary>Settings every API instance under test needs: a known signing secret and a rate limit that tests cannot hit.</summary>
    public static void ApplyAuthSettings(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseSetting("Auth:JwtSecret", JwtSecret);
        builder.UseSetting("Auth:RateLimitPerMinute", "100000");
    }

    // Real staff rows (real password hashes) created once per test run; the seeded 002/003 accounts have no credentials.
    private static readonly Lazy<bool> StaffCreated = new(() =>
    {
        var hash = PasswordHasher.Hash(StaffPassword);
        foreach (var (id, role, email) in new[] { (Admin, "ADMIN", "test-admin@paylink.test"), (Support, "SUPPORT", "test-support@paylink.test"), (Agent, "AGENT", "test-agent@paylink.test") })
        {
            using var source = NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);
            using var command = source.CreateCommand(
                "INSERT INTO users (id, role, email, password_hash, full_name, status) VALUES (@id, @role, @email, @hash, @role, 'ACTIVE') ON CONFLICT DO NOTHING");
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("role", role);
            command.Parameters.AddWithValue("email", email);
            command.Parameters.AddWithValue("hash", hash);
            command.ExecuteNonQuery();
            if (role == "AGENT")
            {
                using var wallet = source.CreateCommand("INSERT INTO wallets (id, user_id) SELECT gen_random_uuid(), @id WHERE NOT EXISTS (SELECT 1 FROM wallets WHERE user_id = @id)");
                wallet.Parameters.AddWithValue("id", id);
                wallet.ExecuteNonQuery();
            }
        }
        return true;
    });

    /// <summary>A valid bearer token for an existing user at token version 0 (a user who has never logged out).</summary>
    public static string Token(Guid userId)
    {
        _ = StaffCreated.Value;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = JwtSecret }).Build();
        return new TokenService(config, new Env(), NullLogger<TokenService>.Instance).Issue(userId, "ignored", 0).Token;
    }

    public static void Authorize(HttpRequestMessage request, Guid userId) =>
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token(userId));

    private sealed class Env : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = "/";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    /// <summary>Registers a customer through the real public endpoint (Basic verification).</summary>
    public static async Task<(Guid UserId, Guid WalletId, string Email)> RegisterCustomerAsync(HttpClient client, string? email = null)
    {
        email ??= $"c{Guid.NewGuid():N}@example.com";
        var response = await client.PostAsJsonAsync("/api/auth/register", new { email, password = "Customer-pass-1", fullName = "Test Customer" });
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (json.GetProperty("userId").GetGuid(), json.GetProperty("walletId").GetGuid(), email);
    }

    public static async Task<HttpResponseMessage> TopUpAsync(HttpClient client, Guid userId, Guid walletId, decimal amount)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/wallets/{walletId}/top-ups")
        { Content = JsonContent.Create(new { amount, method = "SIMULATED_CARD" }) };
        Authorize(request, userId);
        return await client.SendAsync(request);
    }

    public static async Task<JsonElement> WalletAsync(HttpClient client, Guid asUser, Guid walletId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/wallets/{walletId}");
        Authorize(request, asUser);
        return await (await client.SendAsync(request)).Content.ReadFromJsonAsync<JsonElement>();
    }

    private static readonly Lazy<string> Mocks = new(() =>
    {
        var app = MockBillerHost.Build(["--urls=http://127.0.0.1:0", "--Logging:LogLevel:Default=Error", $"--ElectroCo:SigningSecret={ElectroCoSecret}"]);
        app.StartAsync().GetAwaiter().GetResult();
        return app.Urls.First();
    });

    /// <summary>Base URL of the shared mock billers that <see cref="Create"/> wires the API to.</summary>
    public static string MockUrl => Mocks.Value;

    /// <summary>
    /// A meter or account number nobody else uses and that triggers no failure switch (not 000 or 999 at the end).
    /// Tests that need a bill of a particular size use one, because the mock's bills are keyed by number.
    /// </summary>
    public static string UniqueNumber() => $"{Random.Shared.Next(10_000, 99_999)}{Random.Shared.Next(1, 9)}01";

    /// <summary>Tells a mock biller that this number owes <paramref name="amount"/> (D-16: the payment must equal the bill).</summary>
    public static async Task SetBillAsync(string mockUrl, string number, decimal amount)
    {
        using var http = new HttpClient();
        var response = await http.PostAsync(
            $"{mockUrl}/test/bills/{number}/{amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}", null);
        response.EnsureSuccessStatusCode();
    }

    public static WebApplicationFactory<Program> Create(
        WebApplicationFactory<Program> factory,
        Dictionary<string, string>? settings = null,
        INotificationSender? sender = null) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Workers:Enabled", "false");
            ApplyAuthSettings(builder);
            builder.UseSetting("RabbitMq:Host", "");
            builder.UseSetting(
                "ConnectionStrings:PayLink",
                RequiresDatabaseFactAttribute.ConnectionString ?? "");

            builder.UseSetting("Billers:ElectroCo:BaseUrl", Mocks.Value + "/electroco/");
            builder.UseSetting("Billers:ElectroCo:SigningSecret", ElectroCoSecret);
            builder.UseSetting("Billers:AquaCo:BaseUrl", Mocks.Value + "/aquaco/");

            foreach (var (key, value) in settings ?? [])
                builder.UseSetting(key, value);

            if (sender is not null)
            {
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<INotificationSender>();
                    services.AddSingleton<INotificationSender>(sender);
                });
            }
        });

    /// <summary>Creates a funded customer and pays one bill (default: the mock's 350.00 EGP bill, D-16). A number ending in 000 is refused.</summary>
    public static async Task<(Guid Id, string Reference, string Status)> PayAsync(
        HttpClient client,
        string service,
        string number,
        decimal amount = MockBillerHost.DefaultBill)
    {
        var (customerId, walletId, _) = await RegisterCustomerAsync(client);
        await TopUpAsync(client, customerId, walletId, 1000m);

        var field = service == Water ? "account_number" : "meter_number";

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/payments")
        {
            Content = JsonContent.Create(new
            {
                serviceId = service,
                amount,
                inputs = new Dictionary<string, string>
                {
                    [field] = number
                }
            }),
        };

        Authorize(request, customerId);

        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var payment = await (await client.SendAsync(request))
            .Content.ReadFromJsonAsync<JsonElement>();

        return (
            payment.GetProperty("id").GetGuid(),
            payment.GetProperty("reference").GetString()!,
            payment.GetProperty("status").GetString()!
        );
    }

    public static Task<HttpResponseMessage> SubmitAsync(
        HttpClient client,
        string biller,
        DateOnly date,
        string csv,
        Guid? actor = null)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/support/reconciliation/runs?billerCode={biller}&businessDate={date:yyyy-MM-dd}")
        {
            Content = new StringContent(csv, Encoding.UTF8, "text/csv"),
        };

        Authorize(request, actor ?? Support);

        return client.SendAsync(request);
    }

    public static async Task<JsonElement> ReportAsync(
        HttpClient client,
        Guid runId)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/support/reconciliation/runs/{runId}");

        Authorize(request, Support);

        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    public static async Task<object?> SqlAsync(string sql, object id)
    {
        await using var source =
            NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);

        await using var command = source.CreateCommand(sql);
        command.Parameters.AddWithValue("id", id);

        return await command.ExecuteScalarAsync();
    }
}