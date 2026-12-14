using Npgsql;
using PayLink.Api.Billers;

namespace PayLink.Api.Tests;

public class CatalogTests
{
    private static readonly Guid Admin = new("30000000-0000-0000-0000-000000000001");

    [PostgresFact]
    public async Task NewBiller_IsListedWithItsFields_AndHiddenOnceDisabled()
    {
        var catalog = new CatalogService(NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("PAYLINK_TEST_DB")!));
        var code = $"T{Guid.NewGuid():N}"[..20].ToUpperInvariant();

        var billerId = await catalog.CreateBillerAsync(new(code, "Test Net", "testnet"), Admin, default);
        await catalog.CreateServiceAsync(billerId,
            new("Internet bill", "INTERNET", 5m, 500m, "ACTIVE", [new("lineNumber", "Line number", true)]), Admin, default);

        var listed = (await catalog.ListActiveAsync(default)).Single(b => b.Id == billerId);
        Assert.Equal("lineNumber", listed.Services.Single().Fields.Single().Name);

        await catalog.UpdateBillerAsync(billerId, new("Test Net", "DISABLED"), Admin, default);

        Assert.DoesNotContain(await catalog.ListActiveAsync(default), b => b.Id == billerId);
    }

    [PostgresFact]
    public async Task InvalidAmountRange_IsRefused()
    {
        var catalog = new CatalogService(NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("PAYLINK_TEST_DB")!));

        await Assert.ThrowsAsync<ArgumentException>(() => catalog.CreateServiceAsync(Guid.NewGuid(),
            new("x", "WATER", 10m, 5m, "ACTIVE", []), Admin, default));
    }
}
