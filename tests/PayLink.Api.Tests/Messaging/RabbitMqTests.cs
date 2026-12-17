using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using PayLink.Api.Messaging;
using RabbitMQ.Client;

namespace PayLink.Api.Tests.Messaging;

/// <summary>End to end through a real broker: outbox, exchange, queue and consumer.</summary>
[Collection("NotificationDispatch")]
public class RabbitMqTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly RecordingSender _sender = new();

    public RabbitMqTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private static Dictionary<string, string> Broker() => new()
    {
        ["RabbitMq:Host"] = RequiresRabbitMqFactAttribute.Host!,
        ["RabbitMq:Username"] = RequiresRabbitMqFactAttribute.User,
        ["RabbitMq:Password"] = RequiresRabbitMqFactAttribute.Password,
        ["RabbitMq:WorkersEnabled"] = "true",
    };

    private static async Task EventuallyAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 150; i++)
        {
            if (await condition()) return;
            await Task.Delay(200);
        }
        Assert.Fail("The condition was not met within 30 seconds.");
    }

    [RequiresRabbitMqFact]
    public async Task PaymentEvent_IsDeliveredThroughRabbitMq_AndRedeliveryIsHarmless()
    {
        await using var app = TestApp.Create(_factory, Broker(), _sender);
        var client = app.CreateClient();

        var payment = await TestApp.PayAsync(client, TestApp.Electricity, "123456");
        int Sent() => _sender.Sent.Count(m => m.Text.Contains(payment.Reference));
        await EventuallyAsync(() => Task.FromResult(Sent() == 2));

        // Publish the same event again, as after a crash between publishing and marking it.
        await TestApp.SqlAsync("UPDATE outbox_messages SET published_at = NULL WHERE payload->>'paymentId' = @id", payment.Id.ToString());
        await EventuallyAsync(async () => (long)(await TestApp.SqlAsync(
            "SELECT count(*) FROM outbox_messages WHERE payload->>'paymentId' = @id AND published_at IS NOT NULL", payment.Id.ToString()))! == 1);
        await Task.Delay(2000);

        Assert.Equal(2, Sent());
    }

    [RequiresRabbitMqFact]
    public async Task SettlementFile_IsProcessedThroughRabbitMq()
    {
        await using var app = TestApp.Create(_factory, Broker(), _sender);
        var client = app.CreateClient();

        var response = await TestApp.SubmitAsync(client, "ELECTROCO", new DateOnly(1970, 1, 1),
            $"reference,amount,status\nPL-{Guid.NewGuid():N},5.00,SETTLED\n");
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var runId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await EventuallyAsync(async () =>
            (await TestApp.ReportAsync(client, runId)).GetProperty("status").GetString() == "COMPLETED");
        Assert.Equal(1L, await TestApp.SqlAsync(
            "SELECT count(*) FROM processed_messages p JOIN outbox_messages o ON o.id = p.message_id WHERE o.payload->>'runId' = @id",
            runId.ToString()));
    }

    [RequiresRabbitMqFact]
    public async Task MalformedMessage_GoesToTheDeadLetterQueue()
    {
        await using var app = TestApp.Create(_factory, Broker(), _sender);
        app.CreateClient();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(Broker().ToDictionary(p => p.Key, p => (string?)p.Value)).Build();
        await using var connection = await MessagingSettings.ConnectAsync(configuration, "test", CancellationToken.None);
        await using var channel = await MessagingSettings.CreateChannelAsync(connection, CancellationToken.None);
        await RabbitMqTopology.DeclareAsync(channel, CancellationToken.None);
        var id = Guid.NewGuid().ToString();

        await channel.BasicPublishAsync("", RabbitMqTopology.NotificationsQueue, mandatory: true,
            new BasicProperties { Persistent = true, MessageId = id }, Encoding.UTF8.GetBytes("not json"));

        await EventuallyAsync(async () =>
            (await channel.BasicGetAsync(RabbitMqTopology.Dead(RabbitMqTopology.NotificationsQueue), autoAck: true))
                ?.BasicProperties.MessageId == id);
    }
}
