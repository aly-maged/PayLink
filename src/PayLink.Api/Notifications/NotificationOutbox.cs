using Npgsql;
using PayLink.Api.Messaging;

namespace PayLink.Api.Notifications;

/// <summary>
/// The only way other modules ask for a message. The rows are written in the caller's transaction, so a
/// message exists exactly when the payment result exists. Sending happens later and never affects the payment.
/// With RabbitMQ, the rows are held (no next_attempt_at) until the Notifications consumer receives the event.
/// </summary>
public static class NotificationOutbox
{
    public const string Completed = "PAYMENT_COMPLETED";
    public const string Failed = "PAYMENT_FAILED";
    public const string RefundApproved = "REFUND_APPROVED";
    public const string RefundDeclined = "REFUND_DECLINED";

    public static async Task EnqueueAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid paymentId,
        string template, bool viaBroker, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO notifications (id, user_id, payment_id, channel, template_code, next_attempt_at)
            SELECT gen_random_uuid(), p.customer_id, p.id, c.channel, @template, CASE WHEN @hold THEN NULL ELSE now() END
            FROM payments p CROSS JOIN (VALUES ('SMS'), ('PUSH')) AS c(channel)
            WHERE p.id = @payment
            ON CONFLICT (payment_id, channel, template_code) WHERE payment_id IS NOT NULL DO NOTHING
            """, connection, transaction);
        command.Parameters.AddWithValue("payment", paymentId);
        command.Parameters.AddWithValue("template", template);
        command.Parameters.AddWithValue("hold", viaBroker);
        var added = await command.ExecuteNonQueryAsync(ct);

        if (viaBroker && added > 0)
        {
            var eventType = template switch
            {
                Completed => "payment.completed",
                Failed => "payment.failed",
                RefundApproved => "refund.approved",
                RefundDeclined => "refund.declined",
                _ => "payment.updated",
            };
            await Outbox.AddAsync(connection, transaction, eventType, new { paymentId, template }, ct);
        }
    }
}
