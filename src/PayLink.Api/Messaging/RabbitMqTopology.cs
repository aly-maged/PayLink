using RabbitMQ.Client;

namespace PayLink.Api.Messaging;

public static class MessagingSettings
{
    /// <summary>RabbitMQ is used when a host is configured (Docker Compose always configures it).</summary>
    public static bool Enabled(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration["RabbitMq:Host"]);

    public static Task<IConnection> ConnectAsync(IConfiguration configuration, string name, CancellationToken ct) =>
        new ConnectionFactory
        {
            HostName = configuration["RabbitMq:Host"]!,
            Port = configuration.GetValue("RabbitMq:Port", 5672),
            UserName = configuration["RabbitMq:Username"] ?? "guest",
            Password = configuration["RabbitMq:Password"] ?? "guest",
            // The workers reconnect themselves, which also covers a failed first connection.
            AutomaticRecoveryEnabled = false,
        }.CreateConnectionAsync($"paylink-{name}", ct);

    /// <summary>A channel on which every publish waits for the broker's confirmation and throws without one.</summary>
    public static Task<IChannel> CreateChannelAsync(IConnection connection, CancellationToken ct) =>
        connection.CreateChannelAsync(new CreateChannelOptions(
            publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), ct);
}

/// <summary>
/// One durable topic exchange and, per consumer, a work queue, a retry queue (messages return to the work
/// queue after a delay) and a dead-letter queue. Every process declares the same, so start order is free.
/// </summary>
public static class RabbitMqTopology
{
    public const string Exchange = "paylink.events";
    public const string NotificationsQueue = "paylink.notifications";
    public const string ReconciliationQueue = "paylink.reconciliation";
    private const int RetryDelayMilliseconds = 10_000;

    private static readonly (string Queue, string[] Keys)[] Queues =
    [
        (NotificationsQueue, ["payment.completed", "payment.failed"]),
        (ReconciliationQueue, ["settlement.submitted"]),
    ];

    public static string Retry(string queue) => queue + ".retry";

    public static string Dead(string queue) => queue + ".dead";

    public static async Task DeclareAsync(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(Exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: ct);
        foreach (var (queue, keys) in Queues)
        {
            await DeclareQueueAsync(channel, queue, null, ct);
            await DeclareQueueAsync(channel, Retry(queue), new Dictionary<string, object?>
            {
                ["x-message-ttl"] = RetryDelayMilliseconds,
                ["x-dead-letter-exchange"] = "",
                ["x-dead-letter-routing-key"] = queue,
            }, ct);
            await DeclareQueueAsync(channel, Dead(queue), null, ct);
            foreach (var key in keys)
                await channel.QueueBindAsync(queue, Exchange, key, cancellationToken: ct);
        }
    }

    private static Task DeclareQueueAsync(IChannel channel, string queue, IDictionary<string, object?>? arguments, CancellationToken ct) =>
        channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: arguments, cancellationToken: ct);
}
