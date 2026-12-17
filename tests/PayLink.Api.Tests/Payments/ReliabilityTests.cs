
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using PayLink.Api.Notifications;
using PayLink.Api.Payments;
using PayLink.MockBillers;

namespace PayLink.Api.Tests.Payments;

/// <summary>Hard cases 3 and 5, FR-13 re-queries and crash recovery. Workers are off; each pass is run by hand.</summary>
[Collection("NotificationDispatch")]
public class ReliabilityTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Electricity = "00000000-0000-0000-0002-000000000001";

    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _client;

    private sealed class FailingNotificationSender : INotificationSender
    {
        public Task SendAsync(NotificationMessage message, CancellationToken ct)
        {
            throw new HttpRequestException("Simulated provider downtime.");
        }
    }

    public ReliabilityTests(WebApplicationFactory<Program> factory)
    {
        var mocks = MockBillerHost.Build(["--urls=http://127.0.0.1:0", "--SlowSeconds=3", "--Logging:LogLevel:Default=Error", $"--ElectroCo:SigningSecret={TestApp.ElectroCoSecret}"]);
        mocks.StartAsync().GetAwaiter().GetResult();
        var url = mocks.Urls.First();

        _app = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:PayLink", RequiresDatabaseFactAttribute.ConnectionString ?? "");
            builder.UseSetting("Workers:Enabled", "false");
            builder.UseSetting("Billers:ElectroCo:BaseUrl", url + "/electroco/");
            builder.UseSetting("Billers:ElectroCo:SigningSecret", TestApp.ElectroCoSecret);
            builder.UseSetting("Billers:TimeoutSeconds", "1");
            builder.UseSetting("Notifications:RetryDelaySeconds", "0");

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<INotificationSender>();
                services.AddSingleton<INotificationSender, FailingNotificationSender>();
            });
        });

        _client = _app.CreateClient();
    }

    private async Task<JsonElement> PayAsync(string meter)
    {
        var account = await (await _client.PostAsJsonAsync("/api/accounts",
            new { fullName = "Test", phoneNumber = "01" + Random.Shared.NextInt64(100_000_000, 999_999_999) })).Content.ReadFromJsonAsync<JsonElement>();

        await _client.PostAsJsonAsync($"/api/wallets/{account.GetProperty("walletId").GetGuid()}/top-ups",
            new { amount = 1000m, method = "SIMULATED_CARD" });

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/payments")
        {
            Content = JsonContent.Create(new
            {
                serviceId = Electricity,
                amount = 100m,
                inputs = new Dictionary<string, string> { ["meter_number"] = meter }
            }),
        };

        request.Headers.Add("X-Actor-Id", account.GetProperty("userId").GetGuid().ToString());
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        return await (await _client.SendAsync(request)).Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<object?> SqlAsync(string sql, Guid id)
    {
        await using var source = NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);
        await using var command = source.CreateCommand(sql);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync();
    }

    private async Task RunAsync<T>(Func<T, Task> job) where T : notnull
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await job(scope.ServiceProvider.GetRequiredService<T>());
    }

    [RequiresDatabaseFact]
    public async Task HardCase5_ProvidersDown_PaymentCompletes_ThenUndeliveredAfterThreeRetries()
    {
        var payment = await PayAsync("123456");
        var id = payment.GetProperty("id").GetGuid();

        Assert.Equal("COMPLETED", payment.GetProperty("status").GetString());

        for (var i = 0; i < 6; i++)
            await RunAsync<NotificationDispatcher>(d => d.DispatchDueAsync(CancellationToken.None));

        Assert.Equal(2L, await SqlAsync(
            "SELECT count(*) FROM notifications WHERE payment_id = @id AND status = 'UNDELIVERED' AND attempt_count = 4",
            id));

        Assert.Equal("COMPLETED", await SqlAsync(
            "SELECT status FROM payments WHERE id = @id", id));
    }

    [RequiresDatabaseFact]
    public async Task UnknownPayment_IsResolvedByRequery()
    {
        var id = (await PayAsync("123999")).GetProperty("id").GetGuid();

        await SqlAsync("UPDATE payments SET next_retry_at = now() WHERE id = @id", id);

        await RunAsync<PaymentRecovery>(r => r.RequeryDueAsync(CancellationToken.None));

        Assert.Equal("COMPLETED", await SqlAsync(
            "SELECT status FROM payments WHERE id = @id", id));

        Assert.Equal(2L, await SqlAsync(
            "SELECT count(*) FROM notifications WHERE payment_id = @id", id));
    }

    [RequiresDatabaseFact]
    public async Task StuckPayment_BecomesUnknown_AndIsNotRefunded()
    {
        var id = (await PayAsync("123456")).GetProperty("id").GetGuid();

        // Put a payment back into the state a crash would leave it in.
        await SqlAsync(
            "UPDATE payments SET status = 'SENT_TO_BILLER', updated_at = now() - interval '1 hour' WHERE id = @id",
            id);

        await RunAsync<PaymentRecovery>(r => r.RecoverStuckAsync(CancellationToken.None));

        Assert.Equal("UNKNOWN", await SqlAsync(
            "SELECT status FROM payments WHERE id = @id", id));

        Assert.Equal(0L, await SqlAsync(
            "SELECT count(*) FROM refunds WHERE payment_id = @id", id));
    }
}
