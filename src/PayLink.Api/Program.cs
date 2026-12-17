using Npgsql;
using PayLink.Api;
using PayLink.Api.Billers;
using PayLink.Api.Catalog;
using PayLink.Api.Messaging;
using PayLink.Api.Notifications;
using PayLink.Api.Payments;
using PayLink.Api.Reconciliation;
using PayLink.Api.Security;
using PayLink.Api.Wallets;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("PayLink")
    ?? "Host=localhost;Port=5432;Database=paylink;Username=paylink_user;Password=change-me";

builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));
builder.Services.AddScoped<WalletService>();
builder.Services.AddScoped<ActorService>();
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddBillers();
builder.Services.AddHttpClient<INotificationSender, HttpNotificationSender>((provider, client) =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    client.BaseAddress = new Uri(configuration["Notifications:BaseUrl"] ?? "http://localhost:5200/notifications/");
    client.Timeout = TimeSpan.FromSeconds(configuration.GetValue("Notifications:TimeoutSeconds", 5));
});
builder.Services.AddScoped<NotificationDispatcher>();
builder.Services.AddScoped<PaymentRecovery>();
builder.Services.AddHostedService<RecoveryWorker>();
builder.Services.AddHostedService<NotificationWorker>();
builder.Services.AddScoped<PaymentEventHandler>();
builder.Services.AddScoped<ReconciliationService>();
builder.Services.AddReconciliationAndMessagingWorkers();
builder.Services.AddOpenApi();

var app = builder.Build();

app.MapGet("/", () => Results.Ok(new { Message = "PayLink API is running" }));

app.MapGet("/db-test", async (NpgsqlDataSource dataSource, CancellationToken cancellationToken) =>
{
    await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
    await using var command = new NpgsqlCommand("SELECT current_database()", connection);
    var databaseName = await command.ExecuteScalarAsync(cancellationToken);
    return Results.Ok(new { Message = "Connected successfully!", Database = databaseName });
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
app.MapReconciliationEndpoints();
app.MapOpenApi();

app.Run();

public partial class Program { }
