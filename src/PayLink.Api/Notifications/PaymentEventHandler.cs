using Npgsql;
using PayLink.Api.Messaging;

namespace PayLink.Api.Notifications;

/// <summary>
/// Handles payment.completed and payment.failed: releases the messages that were held for the event and
/// makes the first attempt. Retries stay with <see cref="NotificationDispatcher"/> and NotificationWorker.
/// </summary>
public sealed class PaymentEventHandler(NpgsqlDataSource dataSource, NotificationDispatcher dispatcher)
{
    public const string Consumer = "notifications";

    public async Task HandleAsync(Guid messageId, Guid paymentId, string template, CancellationToken ct)
    {
        await using (var connection = await dataSource.OpenConnectionAsync(ct))
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            if (!await Inbox.TryClaimAsync(connection, transaction, Consumer, messageId, ct)) return;

            await using var release = new NpgsqlCommand("""
                UPDATE notifications SET next_attempt_at = now(), updated_at = now()
                WHERE payment_id = @payment AND template_code = @template
                  AND status = 'PENDING' AND attempt_count = 0 AND next_attempt_at IS NULL
                """, connection, transaction);
            release.Parameters.AddWithValue("payment", paymentId);
            release.Parameters.AddWithValue("template", template);
            await release.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
        }

        await dispatcher.DispatchForPaymentAsync(paymentId, ct);
    }
}
