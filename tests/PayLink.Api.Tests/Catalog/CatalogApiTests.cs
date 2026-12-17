
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace PayLink.Api.Tests.Catalog;

/// <summary>FR-6 and FR-7 against the real API and database.</summary>
public class CatalogApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid SeedAdminId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private readonly WebApplicationFactory<Program> _factory;

    public CatalogApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private HttpClient CreateClient() =>
        _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Workers:Enabled", "false");
            builder.UseSetting("ConnectionStrings:PayLink", RequiresDatabaseFactAttribute.ConnectionString ?? "");
        }).CreateClient();

    private static string NewCode() => "T" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, object? body = null, Guid? actor = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (actor is not null) request.Headers.Add("X-Actor-Id", actor.Value.ToString());
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private static object MeterField() =>
        new { name = "meter_number", label = "Meter number", type = "string", required = true, pattern = "^[0-9]{6,12}$" };

    [RequiresDatabaseFact]
    public async Task PublicList_ShowsActiveBillersWithInputFields_AndHidesDisabledOnes()
    {
        var client = CreateClient();

        var response = await client.GetAsync("/api/billers");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var billers = (await ReadJsonAsync(response)).EnumerateArray().ToList();
        var codes = billers.Select(b => b.GetProperty("code").GetString()).ToList();
        Assert.True(codes.Contains("ELECTROCO") && codes.Contains("AQUACO") && codes.Contains("TOPUPNET"), "seeded active billers are listed");
        Assert.False(codes.Contains("NETCO"), "disabled biller is hidden");

        var electro = billers.Single(b => b.GetProperty("code").GetString() == "ELECTROCO");
        var service = electro.GetProperty("services")[0];
        Assert.Equal("meter_number", service.GetProperty("inputFields")[0].GetProperty("name").GetString());
        Assert.False(electro.TryGetProperty("adapterKey", out _), "internal adapter key is not exposed to customers");
    }

    [RequiresDatabaseFact]
    public async Task AdminEndpoint_WithoutActorHeader_Returns401()
    {
        var response = await SendAsync(CreateClient(), HttpMethod.Get, "/api/admin/billers");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task AdminEndpoint_AsCustomer_Returns403()
    {
        var client = CreateClient();
        var phone = "01" + Random.Shared.NextInt64(100_000_000, 999_999_999);
        var account = await ReadJsonAsync(await SendAsync(client, HttpMethod.Post, "/api/accounts", new { fullName = "Cust", phoneNumber = phone }));
        var customerId = account.GetProperty("userId").GetGuid();

        var response = await SendAsync(client, HttpMethod.Post, "/api/admin/billers", new { code = NewCode(), name = "X", adapterKey = "xx" }, customerId);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task Admin_CanAddServiceAndDisableIt_AndDisableTheBiller_WithAuditTrail()
    {
        var client = CreateClient();
        var code = NewCode();

        var created = await SendAsync(client, HttpMethod.Post, "/api/admin/billers", new { code, name = "Test biller", adapterKey = "test_adapter" }, SeedAdminId);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var billerId = (await ReadJsonAsync(created)).GetProperty("id").GetGuid();

        var service = await SendAsync(client, HttpMethod.Post, $"/api/admin/billers/{billerId}/services",
            new { code = "TEST_SERVICE", name = "Test service", inputFields = new[] { MeterField() }, minAmount = 5.00m, maxAmount = 500.00m }, SeedAdminId);
        Assert.Equal(HttpStatusCode.Created, service.StatusCode);
        var serviceId = (await ReadJsonAsync(service)).GetProperty("id").GetGuid();

        var visible = await ReadJsonAsync(await client.GetAsync($"/api/billers/{billerId}"));
        Assert.Equal(1, visible.GetProperty("services").GetArrayLength());
        Assert.Equal(500.00m, visible.GetProperty("services")[0].GetProperty("maxAmount").GetDecimal());

        var edited = await SendAsync(client, HttpMethod.Put, $"/api/admin/services/{serviceId}",
            new { name = "Renamed service", inputFields = new[] { MeterField() }, minAmount = 10.00m, maxAmount = 600.00m }, SeedAdminId);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal("Renamed service", (await ReadJsonAsync(edited)).GetProperty("name").GetString());

        await SendAsync(client, HttpMethod.Post, $"/api/admin/services/{serviceId}/disable", null, SeedAdminId);
        var withoutService = await ReadJsonAsync(await client.GetAsync($"/api/billers/{billerId}"));
        Assert.Equal(0, withoutService.GetProperty("services").GetArrayLength());

        await SendAsync(client, HttpMethod.Post, $"/api/admin/billers/{billerId}/disable", null, SeedAdminId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/billers/{billerId}")).StatusCode);
        var publicCodes = (await ReadJsonAsync(await client.GetAsync("/api/billers"))).EnumerateArray().Select(b => b.GetProperty("code").GetString());
        Assert.False(publicCodes.Contains(code), "disabled biller is not in the customer list");

        var adminCodes = (await ReadJsonAsync(await SendAsync(client, HttpMethod.Get, "/api/admin/billers", null, SeedAdminId)))
            .EnumerateArray().Select(b => b.GetProperty("code").GetString());
        Assert.True(adminCodes.Contains(code), "admin still sees the disabled biller");

        // FR-25: biller created, service created, service updated, service disabled, biller disabled.
        Assert.Equal(2, await CountAuditRowsAsync(billerId));
        Assert.Equal(3, await CountAuditRowsAsync(serviceId));
    }

    [RequiresDatabaseFact]
    public async Task CreateBiller_WithDuplicateCode_Returns409()
    {
        var client = CreateClient();
        var body = new { code = NewCode(), name = "Dup", adapterKey = "dup_adapter" };
        await SendAsync(client, HttpMethod.Post, "/api/admin/billers", body, SeedAdminId);

        var second = await SendAsync(client, HttpMethod.Post, "/api/admin/billers", body, SeedAdminId);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task CreateService_WithMaxBelowMin_Returns400()
    {
        var client = CreateClient();
        var biller = await ReadJsonAsync(await SendAsync(client, HttpMethod.Post, "/api/admin/billers", new { code = NewCode(), name = "B", adapterKey = "b_adapter" }, SeedAdminId));
        var billerId = biller.GetProperty("id").GetGuid();

        var response = await SendAsync(client, HttpMethod.Post, $"/api/admin/billers/{billerId}/services",
            new { code = "BAD_RANGE", name = "Bad", inputFields = Array.Empty<object>(), minAmount = 100m, maxAmount = 10m }, SeedAdminId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task CreateService_ForUnknownBiller_Returns404()
    {
        var response = await SendAsync(CreateClient(), HttpMethod.Post, $"/api/admin/billers/{Guid.NewGuid()}/services",
            new { code = "ORPHAN", name = "Orphan", inputFields = Array.Empty<object>(), minAmount = 5m, maxAmount = 10m }, SeedAdminId);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task<long> CountAuditRowsAsync(Guid entityId)
    {
        await using var dataSource = NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);
        await using var command = dataSource.CreateCommand("SELECT count(*) FROM audit_logs WHERE entity_id = @id");
        command.Parameters.AddWithValue("id", entityId);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
