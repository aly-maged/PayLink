using Npgsql;

namespace PayLink.Api.Fraud;

public static class FraudDataReader
{
    /// <summary>
    /// Loads the rule inputs. Must run while the customer's wallet is locked and before the new payment is inserted.
    /// The daily total counts amounts (not fees) of completed and in-flight payments (D-02).
    /// </summary>
    public static async Task<FraudContext> LoadAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid userId, decimal amount,
        decimal serviceMin, decimal serviceMax, DateTimeOffset now, DateTimeOffset dayStart, int windowSeconds, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT u.blocked_until,
                   (SELECT count(*) FROM payments p WHERE p.customer_id = u.id
                        AND p.created_at > GREATEST(@since, COALESCE(u.velocity_reset_at, '-infinity'::timestamptz))),
                   (SELECT COALESCE(SUM(p.amount), 0) FROM payments p WHERE p.customer_id = u.id AND p.created_at >= @day
                        AND p.status IN ('COMPLETED','FUNDS_HELD','SENT_TO_BILLER','UNKNOWN')),
                   (SELECT value FROM limit_settings WHERE kind = 'DAILY' AND verification_level = u.verification_level),
                   (SELECT value FROM limit_settings WHERE kind = 'SINGLE_MIN'),
                   (SELECT value FROM limit_settings WHERE kind = 'SINGLE_MAX')
            FROM users u WHERE u.id = @user
            """, c, t);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("since", now.AddSeconds(-windowSeconds).ToUniversalTime());
        command.Parameters.AddWithValue("day", dayStart.ToUniversalTime());
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new FraudContext(now,
            reader.IsDBNull(0) ? null : reader.GetFieldValue<DateTimeOffset>(0),
            (int)reader.GetInt64(1), amount,
            // Both the global range and the service's catalog range apply (D-03).
            Math.Max(reader.GetDecimal(4), serviceMin), Math.Min(reader.GetDecimal(5), serviceMax),
            reader.GetDecimal(2), reader.GetDecimal(3));
    }
}
