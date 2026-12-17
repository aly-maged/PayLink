using System.Text.Json;
using Npgsql;

namespace PayLink.Api.Messaging;

public sealed record OutboxMessage(Guid Id, string Type, string Payload);

public static class Outbox
{
    /// <summary>Writes an event in the caller's transaction: it exists exactly when the business change does.</summary>
    public static async Task AddAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string type,
        object payload, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            "INSERT INTO outbox_messages (id, type, payload) VALUES (@id, @type, @payload::jsonb)", connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("type", type);
        command.Parameters.AddWithValue("payload", JsonSerializer.Serialize(payload, JsonSerializerOptions.Web));
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Publishes waiting events and marks those the broker confirmed. A crash between the confirmation and
    /// the commit publishes them again, so consumers must accept duplicates.
    /// </summary>
    public static async Task<int> PublishPendingAsync(NpgsqlDataSource dataSource,
        Func<OutboxMessage, CancellationToken, Task> publish, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        var waiting = new List<OutboxMessage>();
        await using (var select = new NpgsqlCommand("""
            SELECT id, type, payload::text FROM outbox_messages WHERE published_at IS NULL
            ORDER BY created_at LIMIT 50 FOR UPDATE SKIP LOCKED
            """, connection, transaction))
        {
            await using var reader = await select.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                waiting.Add(new OutboxMessage(reader.GetGuid(0), reader.GetString(1), reader.GetString(2)));
        }

        var confirmed = new List<Guid>();
        try
        {
            foreach (var message in waiting)
            {
                await publish(message, ct);
                confirmed.Add(message.Id);
            }
        }
        finally
        {
            // Also after a failure: what the broker already confirmed is not sent again.
            if (confirmed.Count > 0)
            {
                await using var update = new NpgsqlCommand(
                    "UPDATE outbox_messages SET published_at = now() WHERE id = ANY(@ids)", connection, transaction);
                update.Parameters.AddWithValue("ids", confirmed.ToArray());
                await update.ExecuteNonQueryAsync(CancellationToken.None);
                await transaction.CommitAsync(CancellationToken.None);
            }
        }

        return confirmed.Count;
    }
}

public static class Inbox
{
    /// <summary>
    /// False if this consumer has already finished the message. The row commits with the consumer's work,
    /// so a failed attempt leaves no trace and the message can be handled again.
    /// </summary>
    public static async Task<bool> TryClaimAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string consumer, Guid messageId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            "INSERT INTO processed_messages (consumer, message_id) VALUES (@consumer, @id) ON CONFLICT DO NOTHING",
            connection, transaction);
        command.Parameters.AddWithValue("consumer", consumer);
        command.Parameters.AddWithValue("id", messageId);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }
}
