namespace PayLink.Api.Reconciliation;

/// <summary>Used only when RabbitMQ is not configured, so that submitted files are still processed.</summary>
public sealed class ReconciliationWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<ReconciliationWorker> logger)
    : PeriodicWorker(scopes, configuration, logger)
{
    private readonly ILogger _logger = logger;

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var reconciliation = services.GetRequiredService<ReconciliationService>();
        foreach (var id in await reconciliation.PendingRunsAsync(ct))
        {
            try
            {
                await reconciliation.ProcessAsync(id, null, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                _logger.LogError(e, "Reconciliation of run {Run} failed; it will be tried again", id);
            }
        }
    }
}
