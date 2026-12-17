using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PayLink.Api.Messaging;
using PayLink.Api.Notifications;

namespace PayLink.Api.Tests.Messaging;

/// <summary>Outbox and idempotent consumer behavior. No broker: the handler is called as a delivery would.</summary>
[Collection("NotificationDispatch")]
public class MessagingTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _client;
    private readonly RecordingSender _sender = new();

    public MessagingTests(WebApplicationFactory<Program> factory)
    {
        // A configured host switches the application to broker mode; with workers off nothing connects.
        _app = TestApp.Create(factory, new() { ["RabbitMq:Host"] = "broker.invalid" }, _sender);
        _client = _app.CreateClient();
    }

    private static async Task<Guid> EventIdAsync(Guid paymentId) => (Guid)(await TestApp.SqlAsync(
        "SELECT id FROM outbox_messages WHERE type = 'payment.completed' AND payload->>'paymentId' = @id", paymentId.ToString()))!;

    [RequiresDatabaseFact]
    public async Task Notifications_WaitForTheEvent_AndADuplicateSendsNothingMore()
    {
        var payment = await TestApp.PayAsync(_client, TestApp.Electricity, "123456");
        var messageId = await EventIdAsync(payment.Id);
        Assert.Equal(2L, await TestApp.SqlAsync(
            "SELECT count(*) FROM notifications WHERE payment_id = @id AND next_attempt_at IS NULL AND attempt_count = 0", payment.Id));

        for (var i = 0; i < 2; i++)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandleAsync(messageId, payment.Id, NotificationOutbox.Completed, CancellationToken.None);
        }

        Assert.Equal(2, _sender.Sent.Count(m => m.Text.Contains(payment.Reference)));
    }

    [RequiresDatabaseFact]
    public async Task BrokerFailure_LeavesTheEventInTheOutbox()
    {
        var payment = await TestApp.PayAsync(_client, TestApp.Electricity, "123456");
        var messageId = await EventIdAsync(payment.Id);
        await using var source = NpgsqlDataSource.Create(RequiresDatabaseFactAttribute.ConnectionString!);

        await Assert.ThrowsAsync<IOException>(() => Outbox.PublishPendingAsync(source,
            (_, _) => throw new IOException("Simulated broker outage."), CancellationToken.None));

        Assert.Equal(1L, await TestApp.SqlAsync(
            "SELECT count(*) FROM outbox_messages WHERE id = @id AND published_at IS NULL", messageId));
    }
}
