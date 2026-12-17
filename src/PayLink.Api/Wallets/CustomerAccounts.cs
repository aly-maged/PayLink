using Npgsql;

namespace PayLink.Api.Wallets;

public sealed record CustomerAccount(Guid WalletId, bool Verified, DateTimeOffset? BlockedUntil, DateTimeOffset? VelocityBlockedUntil);

/// <summary>What the Accounts module exposes to payment processing.</summary>
public static class CustomerAccounts
{
    /// <summary>Locks the customer's wallet until the transaction ends, then reads the account.</summary>
    public static async Task<CustomerAccount?> LockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid customerId, CancellationToken cancellationToken)
    {
        Guid walletId;
        await using (var lookup = new NpgsqlCommand("""
            SELECT w.id FROM wallets w JOIN users u ON u.id = w.user_id
            WHERE u.id = @id AND u.role = 'CUSTOMER';
            """, connection, transaction))
        {
            lookup.Parameters.AddWithValue("id", customerId);
            if (await lookup.ExecuteScalarAsync(cancellationToken) is not Guid found) return null;
            walletId = found;
        }

        await WalletLedger.LockWalletAsync(connection, transaction, walletId, cancellationToken);

        // Read after the lock, so a block written by the previous payment is visible.
        await using var command = new NpgsqlCommand(
            "SELECT verification_level, blocked_until, velocity_blocked_until FROM users WHERE id = @id;",
            connection, transaction);
        command.Parameters.AddWithValue("id", customerId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new CustomerAccount(walletId, reader.GetString(0) == "VERIFIED",
            reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2));
    }

    public static async Task BlockForVelocityAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid customerId, DateTimeOffset until, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "UPDATE users SET velocity_blocked_until = @until WHERE id = @id;", connection, transaction);
        command.Parameters.AddWithValue("until", until.ToUniversalTime());
        command.Parameters.AddWithValue("id", customerId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
