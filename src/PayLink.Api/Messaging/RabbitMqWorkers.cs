using System.Text;
using System.Text.Json;
using Npgsql;
using PayLink.Api.Notifications;
using PayLink.Api.Reconciliation;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PayLink.Api.Messaging;

/// <summary>Keeps one RabbitMQ channel alive and starts again after any failure.</summary>
public abstract class RabbitMqWorker(IConfiguration configuration, ILogger logger) : BackgroundService
{
    protected abstract Task RunAsync(IChannel channel, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await MessagingSettings.ConnectAsync(configuration, GetType().Name, stoppingToken);
                await using var channel = await MessagingSettings.CreateChannelAsync(connection, stoppingToken);
                await RabbitMqTopology.DeclareAsync(channel, stoppingToken);
                await RunAsync(channel, stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "{Worker} lost RabbitMQ or failed; reconnecting", GetType().Name);
            }
            catch (Exception)
            {
                return; // shutting down
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}

/// <summary>Moves events from the outbox to the exchange. They wait in PostgreSQL while the broker is down.</summary>
public sealed class OutboxPublisherWorker(NpgsqlDataSource dataSource, IConfiguration configuration,
    ILogger<OutboxPublisherWorker> logger) : RabbitMqWorker(configuration, logger)
{
    protected override async Task RunAsync(IChannel channel, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && channel.IsOpen)
        {
            var published = await Outbox.PublishPendingAsync(dataSource, async (message, token) =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var properties = new BasicProperties
                {
                    Persistent = true,
                    MessageId = message.Id.ToString(),
                    Type = message.Type,
                    ContentType = "application/json",
                };
                await channel.BasicPublishAsync(RabbitMqTopology.Exchange, message.Type, mandatory: true,
                    properties, Encoding.UTF8.GetBytes(message.Payload), timeout.Token);
            }, ct);

            if (published == 0) await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }
}

/// <summary>
/// Manual acknowledgement: a message is removed only after its work committed, or after a copy was confirmed
/// in the retry or dead-letter queue. A crash in between means it is delivered again (at least once).
/// </summary>
public abstract class RabbitMqConsumerWorker(string queue, IServiceScopeFactory scopes, IConfiguration configuration,
    ILogger logger) : RabbitMqWorker(configuration, logger)
{
    private const string AttemptHeader = "x-attempt";
    private readonly IConfiguration _configuration = configuration;
    private readonly ILogger _logger = logger;

    protected abstract Task HandleAsync(IServiceProvider services, Guid messageId, JsonElement payload, CancellationToken ct);

    protected virtual Task GiveUpAsync(IServiceProvider services, JsonElement payload, Exception error, CancellationToken ct) =>
        Task.CompletedTask;

    protected override async Task RunAsync(IChannel channel, CancellationToken ct)
    {
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, cancellationToken: ct);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => ReceiveAsync(channel, delivery, ct);
        await channel.BasicConsumeAsync(queue, autoAck: false, consumer, ct);

        while (channel.IsOpen) await Task.Delay(TimeSpan.FromSeconds(1), ct);
    }

    private async Task ReceiveAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken ct)
    {
        try
        {
            var body = delivery.Body.ToArray();
            var messageId = delivery.BasicProperties.MessageId;
            var attempt = delivery.BasicProperties.Headers?.TryGetValue(AttemptHeader, out var value) == true
                ? Convert.ToInt32(value)
                : 1;
            var maxAttempts = _configuration.GetValue("RabbitMq:MaxDeliveryAttempts", 10);

            try
            {
                if (!Guid.TryParse(messageId, out var id)) throw new JsonException("The message has no valid id.");
                using var document = JsonDocument.Parse(body);
                await using var scope = scopes.CreateAsyncScope();
                await HandleAsync(scope.ServiceProvider, id, document.RootElement, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                var poison = e is JsonException or KeyNotFoundException or FormatException;
                var dead = poison || attempt >= maxAttempts;
                _logger.LogWarning(e, "Attempt {Attempt} failed for message {Id} from {Queue}; {Next}",
                    attempt, messageId, queue, dead ? "dead-lettered" : "will retry");

                if (dead && !poison)
                {
                    using var document = JsonDocument.Parse(body);
                    await using var scope = scopes.CreateAsyncScope();
                    await GiveUpAsync(scope.ServiceProvider, document.RootElement, e, ct);
                }

                var properties = new BasicProperties
                {
                    Persistent = true,
                    MessageId = messageId,
                    Type = delivery.BasicProperties.Type,
                    ContentType = "application/json",
                    Headers = new Dictionary<string, object?> { [AttemptHeader] = attempt + 1 },
                };
                var target = dead ? RabbitMqTopology.Dead(queue) : RabbitMqTopology.Retry(queue);
                await channel.BasicPublishAsync("", target, mandatory: true, properties, body, ct);
            }

            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // The message could not be settled. Closing the channel returns it to the queue.
            _logger.LogError(e, "Could not settle a message from {Queue}", queue);
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            await channel.CloseAsync(ct);
        }
    }
}

public sealed class NotificationConsumerWorker(IServiceScopeFactory scopes, IConfiguration configuration,
    ILogger<NotificationConsumerWorker> logger)
    : RabbitMqConsumerWorker(RabbitMqTopology.NotificationsQueue, scopes, configuration, logger)
{
    protected override Task HandleAsync(IServiceProvider services, Guid messageId, JsonElement payload, CancellationToken ct) =>
        services.GetRequiredService<PaymentEventHandler>().HandleAsync(messageId,
            payload.GetProperty("paymentId").GetGuid(), payload.GetProperty("template").GetString()!, ct);
}

public sealed class ReconciliationConsumerWorker(IServiceScopeFactory scopes, IConfiguration configuration,
    ILogger<ReconciliationConsumerWorker> logger)
    : RabbitMqConsumerWorker(RabbitMqTopology.ReconciliationQueue, scopes, configuration, logger)
{
    protected override Task HandleAsync(IServiceProvider services, Guid messageId, JsonElement payload, CancellationToken ct) =>
        services.GetRequiredService<ReconciliationService>().ProcessAsync(payload.GetProperty("runId").GetGuid(), messageId, ct);

    protected override Task GiveUpAsync(IServiceProvider services, JsonElement payload, Exception error, CancellationToken ct) =>
        services.GetRequiredService<ReconciliationService>().MarkFailedAsync(payload.GetProperty("runId").GetGuid(), error.Message, ct);
}
