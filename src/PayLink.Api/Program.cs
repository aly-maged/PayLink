using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;
using PayLink.Api;
using PayLink.Api.Audit;
using PayLink.Api.Billers;
using PayLink.Api.Catalog;
using PayLink.Api.Fees;
using PayLink.Api.Messaging;
using PayLink.Api.Notifications;
using PayLink.Api.Payments;
using PayLink.Api.Reconciliation;
using PayLink.Api.Security;
using PayLink.Api.Wallets;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("PayLink")
    ?? "Host=localhost;Port=5432;Database=paylink;Username=paylink_user;Password=change-me-local-only";

builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));
builder.Services.AddScoped<WalletService>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddScoped<ActorService>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<VerificationService>();
builder.Services.AddHostedService<AdminBootstrap>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Login and registration: a fixed window per client IP, on top of the per-account lockout.
    options.AddPolicy(AuthEndpoints.RateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("Auth:RateLimitPerMinute", 20),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        }));
});
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<AdminConfigService>();
builder.Services.AddScoped<AdminReportingService>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<RefundService>();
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
app.UseRateLimiter();

// Shows which database the API really uses (user secrets and environment variables can override appsettings).
var dbInfo = new NpgsqlConnectionStringBuilder(connectionString);
app.Logger.LogInformation("Database: {Host}:{Port}/{Database} as {User} (password length {Length})",
    dbInfo.Host, dbInfo.Port, dbInfo.Database, dbInfo.Username, dbInfo.Password?.Length ?? 0);

app.MapGet("/", () => Results.Ok(new { Message = "PayLink API is running" }));

// Used by docker compose, the deployment script and CI: 200 only when the database answers.
app.MapGet("/health", async (NpgsqlDataSource dataSource, CancellationToken cancellationToken) =>
{
    try
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT 1", connection);
        await command.ExecuteScalarAsync(cancellationToken);
        return Results.Ok(new { status = "healthy" });
    }
    catch (Exception e) when (e is NpgsqlException or InvalidOperationException or TimeoutException)
    {
        return Results.Json(new { status = "unhealthy" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapGet("/db-test", async (NpgsqlDataSource dataSource, CancellationToken cancellationToken) =>
{
    await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
    await using var command = new NpgsqlCommand("SELECT current_database()", connection);
    var databaseName = await command.ExecuteScalarAsync(cancellationToken);
    return Results.Ok(new { Message = "Connected successfully!", Database = databaseName });
});

app.MapAuthEndpoints();
app.MapWalletEndpoints();
app.MapCatalogEndpoints();
app.MapAdminConfigEndpoints();
app.MapAdminReportingEndpoints();
app.MapPaymentEndpoints();
app.MapRefundEndpoints();
app.MapReconciliationEndpoints();
app.MapOpenApi();

app.Run();

public partial class Program { }
