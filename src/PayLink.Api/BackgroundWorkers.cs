using PayLink.Api.Notifications;
using PayLink.Api.Payments;

namespace PayLink.Api;

/// <summary>Runs one job every few seconds, starting at once. A failed pass is logged and tried again.</summary>
public abstract class PeriodicWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger logger) : BackgroundService
{
    protected abstract Task RunOnceAsync(IServiceProvider services, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Workers:Enabled", true)) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(configuration.GetValue("Workers:PollSeconds", 5)));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await RunOnceAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "{Worker} pass failed", GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public sealed class RecoveryWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<RecoveryWorker> logger)
    : PeriodicWorker(scopes, configuration, logger)
{
    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var recovery = services.GetRequiredService<PaymentRecovery>();
        await recovery.RecoverStuckAsync(ct);
        await recovery.RequeryDueAsync(ct);
    }
}

/// <summary>Separate from recovery, so a slow SMS provider cannot delay payments.</summary>
public sealed class NotificationWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<NotificationWorker> logger)
    : PeriodicWorker(scopes, configuration, logger)
{
    protected override Task RunOnceAsync(IServiceProvider services, CancellationToken ct) =>
        services.GetRequiredService<NotificationDispatcher>().DispatchDueAsync(ct);
}
