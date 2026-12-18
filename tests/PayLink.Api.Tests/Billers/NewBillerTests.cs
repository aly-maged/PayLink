using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.Billers;

namespace PayLink.Api.Tests.Billers;

/// <summary>Hard case 8: a new biller is one new adapter plus registration; the factory and the payment flow are unchanged.</summary>
public class NewBillerTests
{
    private sealed class NewCoAdapter : IBillerAdapter
    {
        public string Key => "newco";
        public bool SupportsInquiry => true;

        public Task<decimal?> InquireAsync(IReadOnlyDictionary<string, string> inputs, CancellationToken cancellationToken) =>
            Task.FromResult<decimal?>(10m);

        public Task<BillerResult> PayAsync(BillerPayment payment, CancellationToken cancellationToken) =>
            Task.FromResult(new BillerResult(BillerOutcome.Confirmed));
    }

    [Fact]
    public async Task NewAdapter_IsFoundByKey_WithoutChangingTheFactory()
    {
        var factory = new BillerAdapterFactory([new NewCoAdapter()]);

        var adapter = factory.Find("newco");

        Assert.NotNull(adapter);
        var result = await adapter.PayAsync(new BillerPayment("PL-1", new Dictionary<string, string>(), 10m), CancellationToken.None);
        Assert.Equal(BillerOutcome.Confirmed, result.Outcome);
    }

    [Fact]
    public void UnknownKey_IsNotFound()
    {
        var factory = new BillerAdapterFactory([new NewCoAdapter()]);

        Assert.Null(factory.Find("netco"));
    }
}

/// <summary>
/// Hard case 8 through the real API and database: a brand-new biller is one adapter class, one DI registration and
/// configuration rows (biller, service, fee rule). PaymentService, wallets, fees, fraud, notifications and the
/// other adapters are not touched, and a customer pays the new biller end to end.
/// </summary>
public class NewBillerApiTests : IClassFixture<Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>>
{
    private static readonly Guid BillerId = Guid.Parse("00000000-0000-0000-0001-0000000000a1");
    private static readonly Guid ServiceId = Guid.Parse("00000000-0000-0000-0002-0000000000a1");
    private static readonly Guid FeeRuleId = Guid.Parse("00000000-0000-0000-0003-0000000000a1");

    private sealed class NewCoAdapter : IBillerAdapter
    {
        public string Key => "newco";
        public bool SupportsInquiry => true;
        public Task<decimal?> InquireAsync(IReadOnlyDictionary<string, string> inputs, CancellationToken cancellationToken) =>
            Task.FromResult<decimal?>(10m);
        public Task<BillerResult> PayAsync(BillerPayment payment, CancellationToken cancellationToken) =>
            Task.FromResult(new BillerResult(BillerOutcome.Confirmed));
    }

    private readonly HttpClient _client;

    public NewBillerApiTests(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory) =>
        _client = TestApp.Create(factory)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddTransient<IBillerAdapter, NewCoAdapter>()))
            .CreateClient();

    private static async Task AddBillerConfigurationAsync()
    {
        await using var source = Npgsql.NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);
        await using var batch = source.CreateBatch();
        void Add(string sql, params (string, object)[] parameters)
        {
            var command = new Npgsql.NpgsqlBatchCommand(sql);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            batch.BatchCommands.Add(command);
        }
        Add("INSERT INTO billers (id, code, name, adapter_key, status) VALUES (@id, 'NEWCO', 'NewCo', 'newco', 'ACTIVE') ON CONFLICT DO NOTHING", ("id", BillerId));
        Add("""
            INSERT INTO biller_services (id, biller_id, code, name, input_fields, min_amount, max_amount) VALUES
            (@id, @biller, 'NEWCO_BILL', 'NewCo bill',
             '[{"name":"customer_code","label":"Customer code","type":"string","required":true,"pattern":null}]', 5.00, 10000.00)
            ON CONFLICT DO NOTHING
            """, ("id", ServiceId), ("biller", BillerId));
        Add("""
            INSERT INTO fee_rules (id, service_id, strategy, fixed_fee) VALUES (@id, @service, 'FIXED', 1.00) ON CONFLICT DO NOTHING
            """, ("id", FeeRuleId), ("service", ServiceId));
        await batch.ExecuteNonQueryAsync();
    }

    [RequiresDatabaseFact]
    public async Task HardCase8_NewBiller_IsPaidEndToEnd_WithOnlyAnAdapterAndConfiguration()
    {
        await AddBillerConfigurationAsync();
        var (user, wallet, _) = await TestApp.RegisterCustomerAsync(_client);
        await TestApp.TopUpAsync(_client, user, wallet, 100m);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/payments")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                serviceId = ServiceId,
                amount = 10m,
                inputs = new Dictionary<string, string> { ["customer_code"] = "ABC123" },
            }),
        };
        TestApp.Authorize(request, user);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await _client.SendAsync(request);
        var payment = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();

        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("COMPLETED", payment.GetProperty("status").GetString());
        var balance = await TestApp.WalletAsync(_client, TestApp.Support, wallet);
        Assert.Equal(89.00m, balance.GetProperty("availableBalance").GetDecimal()); // 100 - 10 - fee 1.00
    }
}
