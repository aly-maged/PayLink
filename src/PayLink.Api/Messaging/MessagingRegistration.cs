using PayLink.Api.Reconciliation;

namespace PayLink.Api.Messaging;

public static class MessagingRegistration
{
    /// <summary>
    /// Registers the hosted services that depend on configuration. The decision is made when the host starts,
    /// so settings added by the host builder (tests, environment) are seen.
    /// </summary>
    public static IServiceCollection AddReconciliationAndMessagingWorkers(this IServiceCollection services) =>
        services.AddHostedService<BackgroundProcessing>();

    private sealed class BackgroundProcessing(IServiceProvider provider, IConfiguration configuration) : IHostedService
    {
        private readonly List<IHostedService> _workers = [];

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            var enabled = configuration.GetValue("Workers:Enabled", true);
            if (MessagingSettings.Enabled(configuration))
            {
                // RabbitMq:WorkersEnabled lets a test run the broker workers without the periodic ones.
                if (!configuration.GetValue("RabbitMq:WorkersEnabled", enabled)) return;
                _workers.Add(ActivatorUtilities.CreateInstance<OutboxPublisherWorker>(provider));
                _workers.Add(ActivatorUtilities.CreateInstance<NotificationConsumerWorker>(provider));
                _workers.Add(ActivatorUtilities.CreateInstance<ReconciliationConsumerWorker>(provider));
            }
            else
            {
                _workers.Add(ActivatorUtilities.CreateInstance<ReconciliationWorker>(provider));
            }

            foreach (var worker in _workers) await worker.StartAsync(cancellationToken);
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            foreach (var worker in _workers) await worker.StopAsync(cancellationToken);
        }
    }
}
