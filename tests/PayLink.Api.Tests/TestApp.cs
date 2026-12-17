using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using PayLink.Api.Notifications;
using PayLink.MockBillers;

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
    public static readonly Guid Support = Guid.Parse("00000000-0000-0000-0000-0000000000a2");

    private static readonly Lazy<string> Mocks = new(() =>
    {
        var app = MockBillerHost.Build(["--urls=http://127.0.0.1:0", "--Logging:LogLevel:Default=Error", $"--ElectroCo:SigningSecret={ElectroCoSecret}"]);
        app.StartAsync().GetAwaiter().GetResult();
        return app.Urls.First();
    });

    public static WebApplicationFactory<Program> Create(
        WebApplicationFactory<Program> factory,
        Dictionary<string, string>? settings = null,
        INotificationSender? sender = null) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Workers:Enabled", "false");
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

    /// <summary>Creates a funded customer and pays one bill. A number ending in 000 is refused.</summary>
    public static async Task<(Guid Id, string Reference, string Status)> PayAsync(
        HttpClient client,
        string service,
        string number)
    {
        var account = await (await client.PostAsJsonAsync(
            "/api/accounts",
            new
            {
                fullName = "Test",
                phoneNumber = "01" + Random.Shared.NextInt64(100_000_000, 999_999_999)
            }))
            .Content.ReadFromJsonAsync<JsonElement>();

        await client.PostAsJsonAsync(
            $"/api/wallets/{account.GetProperty("walletId").GetGuid()}/top-ups",
            new
            {
                amount = 1000m,
                method = "SIMULATED_CARD"
            });

        var field = service == Water ? "account_number" : "meter_number";

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/payments")
        {
            Content = JsonContent.Create(new
            {
                serviceId = service,
                amount = 100m,
                inputs = new Dictionary<string, string>
                {
                    [field] = number
                }
            }),
        };

        request.Headers.Add(
            "X-Actor-Id",
            account.GetProperty("userId").GetGuid().ToString());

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

        request.Headers.Add(
            "X-Actor-Id",
            (actor ?? Support).ToString());

        return client.SendAsync(request);
    }

    public static async Task<JsonElement> ReportAsync(
        HttpClient client,
        Guid runId)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/support/reconciliation/runs/{runId}");

        request.Headers.Add("X-Actor-Id", Support.ToString());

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