using Npgsql;

namespace PayLink.Api.Notifications;

/// <summary>
/// The only way other modules ask for a message. The rows are written in the caller's transaction, so a
/// message exists exactly when the payment result exists. Sending happens later and never affects the payment.
/// </summary>
public static class NotificationOutbox
{
    public const string Completed = "PAYMENT_COMPLETED";
    public const string Failed = "PAYMENT_FAILED";

    public static async Task EnqueueAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid paymentId,
        string template, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO notifications (id, user_id, payment_id, channel, template_code, next_attempt_at)
            SELECT gen_random_uuid(), p.customer_id, p.id, c.channel, @template, now()
            FROM payments p CROSS JOIN (VALUES ('SMS'), ('PUSH')) AS c(channel)
            WHERE p.id = @payment
            ON CONFLICT (payment_id, channel, template_code) WHERE payment_id IS NOT NULL DO NOTHING
            """, connection, transaction);
        command.Parameters.AddWithValue("payment", paymentId);
        command.Parameters.AddWithValue("template", template);
        await command.ExecuteNonQueryAsync(ct);
    }
}
