using Npgsql;
using PayLink.Api.Billers;
using PayLink.Api.Fees;
using PayLink.Api.Fraud;
using PayLink.Api.Payments;
using PayLink.Api.Wallets;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("PayLink")
    ?? "Host=localhost;Port=5432;Database=paylink;Username=paylink_user;Password=change-me";

builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));
builder.Services.AddScoped<WalletService>();
builder.Services.AddSingleton<WalletLedger>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<CatalogService>();

// Fail at startup, not on the first payment, if the business rules are missing.
builder.Services.AddOptions<FeeOptions>().BindConfiguration("Fees")
    .Validate(o => o.CommissionRate > 0 && o.Categories.Count == 4, "The Fees configuration is incomplete.")
    .ValidateOnStart();
builder.Services.AddOptions<LimitOptions>().BindConfiguration("Limits")
    .Validate(o => o is { DailyBasic: > 0, DailyVerified: > 0, SingleMin: > 0, SingleMax: > 0, VelocityMaxPayments: > 0, VelocityWindowSeconds: > 0, VelocityBlockMinutes: > 0 },
        "The Limits configuration is incomplete.")
    .ValidateOnStart();

var app = builder.Build();

app.MapGet("/", () => Results.Ok(new { Message = "PayLink API is running" }));

app.MapGet("/db-test", async (NpgsqlDataSource dataSource, CancellationToken cancellationToken) =>
{
    await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
    await using var command = new NpgsqlCommand("SELECT current_database()", connection);
    var databaseName = await command.ExecuteScalarAsync(cancellationToken);
    return Results.Ok(new { Message = "Connected successfully!", Database = databaseName });
});

// Used by the deployment: healthy only if the database is reachable and migrated.
app.MapGet("/health", async (NpgsqlDataSource dataSource, CancellationToken cancellationToken) =>
{
    try
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT COUNT(*) FROM payments WHERE false", connection);
        await command.ExecuteScalarAsync(cancellationToken);
        return Results.Ok(new { status = "healthy" });
    }
    catch (NpgsqlException)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
});

var accounts = app.MapGroup("/api/accounts").WithTags("Accounts");
accounts.MapPost("", async (CreateAccountRequest request, WalletService service, CancellationToken cancellationToken) =>
{
    try
    {
        var result = await service.CreateAccountAsync(request, cancellationToken);
        return Results.Created($"/api/wallets/{result.WalletId}", result);
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (PostgresException exception) when (exception.SqlState == "23505")
    {
        return Results.Conflict(new { error = "An account with this phone number already exists." });
    }
});

var wallets = app.MapGroup("/api/wallets").WithTags("Wallets");
wallets.MapGet("/{walletId:guid}", async (Guid walletId, WalletService service, CancellationToken cancellationToken) =>
{
    var result = await service.GetBalanceAsync(walletId, cancellationToken);
    return result is null ? Results.NotFound(new { error = "Wallet was not found." }) : Results.Ok(result);
});

wallets.MapPost("/{walletId:guid}/top-ups", async (Guid walletId, TopUpRequest request, WalletService service, CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await service.TopUpAsync(walletId, request, cancellationToken));
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
});

wallets.MapGet("/{walletId:guid}/ledger", async (Guid walletId, WalletService service, CancellationToken cancellationToken) =>
{
    var result = await service.GetLedgerAsync(walletId, cancellationToken);
    return result is null ? Results.NotFound(new { error = "Wallet was not found." }) : Results.Ok(result);
});

app.MapCatalogEndpoints();
app.MapPaymentEndpoints();

app.Run();

public partial class Program { }
