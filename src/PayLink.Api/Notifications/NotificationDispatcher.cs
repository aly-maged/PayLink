using System.Globalization;
using Npgsql;

namespace PayLink.Api.Notifications;

/// <summary>
/// Sends due messages: one attempt plus 3 retries, then UNDELIVERED (FR-23). No transaction is open while
/// the provider is called. Delivery is at least once: a crash right after a send repeats that message.
/// </summary>
public sealed class NotificationDispatcher(NpgsqlDataSource dataSource, INotificationSender sender,
    IConfiguration configuration, ILogger<NotificationDispatcher> logger)
{
    private const int MaxAttempts = 4;

    /// <summary>Sends only the due messages of one payment (used by the event consumer).</summary>
    public Task DispatchForPaymentAsync(Guid paymentId, CancellationToken ct) => SendDueAsync(paymentId, ct);

    public async Task DispatchDueAsync(CancellationToken ct)
    {
        // A crash during the last attempt must not leave a message PENDING for ever.
        await using (var sweep = dataSource.CreateCommand($"""
            UPDATE notifications SET status = 'UNDELIVERED', next_attempt_at = NULL, updated_at = now()
            WHERE status = 'PENDING' AND attempt_count >= {MaxAttempts} AND next_attempt_at <= now()
            """))
            await sweep.ExecuteNonQueryAsync(ct);

        await SendDueAsync(null, ct);
    }

    private async Task SendDueAsync(Guid? paymentId, CancellationToken ct)
    {
        var retryDelay = configuration.GetValue("Notifications:RetryDelaySeconds", 30);
        // Messages that fail now are due again later, so one pass must not loop over them.
        for (var sent = 0; sent < 100; sent++)
        {
            if (await ClaimAsync(paymentId, ct) is not { } claimed) return;
            var (message, attempt) = claimed;
            string? error = null;
            try
            {
                await sender.SendAsync(message, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(e, "{Channel} attempt {Attempt} failed for notification {Id}", message.Channel, attempt, message.Id);
                error = e.Message.Length > 240 ? e.Message[..240] : e.Message;
            }

            var status = error is null ? "SENT" : attempt >= MaxAttempts ? "UNDELIVERED" : "PENDING";
            await using var update = dataSource.CreateCommand("""
                UPDATE notifications SET status = @status, last_error = @error, updated_at = now(),
                    next_attempt_at = CASE WHEN @status = 'PENDING' THEN now() + make_interval(secs => @delay) END
                WHERE id = @id
                """);
            update.Parameters.AddWithValue("status", status);
            update.Parameters.AddWithValue("error", (object?)error ?? DBNull.Value);
            update.Parameters.AddWithValue("delay", (double)retryDelay);
            update.Parameters.AddWithValue("id", message.Id);
            await update.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>Counts the attempt and leases the row for a minute, so two instances cannot send it together.</summary>
    private async Task<(NotificationMessage, int)?> ClaimAsync(Guid? paymentId, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand($"""
            WITH claimed AS (
                UPDATE notifications SET attempt_count = attempt_count + 1,
                    next_attempt_at = now() + interval '1 minute', updated_at = now()
                WHERE id = (SELECT id FROM notifications
                    WHERE status = 'PENDING' AND attempt_count < {MaxAttempts} AND next_attempt_at <= now()
                        AND (@payment IS NULL OR payment_id = @payment)
                    ORDER BY next_attempt_at LIMIT 1 FOR UPDATE SKIP LOCKED)
                RETURNING id, user_id, payment_id, channel, template_code, attempt_count)
            SELECT c.id, c.channel, c.user_id, u.phone_number, c.template_code, c.attempt_count,
                   p.reference, p.amount, p.total_amount, p.failure_reason
            FROM claimed c JOIN users u ON u.id = c.user_id JOIN payments p ON p.id = c.payment_id
            """);
        command.Parameters.Add(new NpgsqlParameter("payment", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)paymentId ?? DBNull.Value });
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        var reference = reader.GetString(6);
        var text = reader.GetString(4) switch
        {
            NotificationOutbox.Completed => string.Create(CultureInfo.InvariantCulture,
                $"PayLink: payment {reference} of {reader.GetDecimal(7):0.00} EGP completed. Total charged {reader.GetDecimal(8):0.00} EGP."),
            NotificationOutbox.RefundApproved => string.Create(CultureInfo.InvariantCulture,
                $"PayLink: refund for payment {reference} of {reader.GetDecimal(8):0.00} EGP was approved and credited to your wallet."),
            NotificationOutbox.RefundDeclined => string.Create(CultureInfo.InvariantCulture,
                $"PayLink: refund request for payment {reference} of {reader.GetDecimal(8):0.00} EGP was declined."),
            _ => string.Create(CultureInfo.InvariantCulture,
                $"PayLink: payment {reference} of {reader.GetDecimal(7):0.00} EGP failed. {(reader.IsDBNull(9) ? "" : reader.GetString(9) + " ")}{reader.GetDecimal(8):0.00} EGP is back in your wallet."),
        };
        return (new NotificationMessage(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetString(3), text),
            reader.GetInt16(5));
    }
}
