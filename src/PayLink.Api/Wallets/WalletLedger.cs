using Npgsql;
using PayLink.Api.Audit;

namespace PayLink.Api.Wallets;

/// <summary>
/// The Accounts and Wallet module's write operations used by payments (ADR-003). Every method runs inside the
/// caller's transaction, so the ledger entry, its audit row and the payment change commit together.
/// </summary>
public static class WalletLedger
{
    /// <summary>Locks the customer's wallet row. All new payments of one account are therefore serialized.</summary>
    public static async Task<Guid?> LockWalletAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid userId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT id FROM wallets WHERE user_id = @user FOR UPDATE", c, t);
        command.Parameters.AddWithValue("user", userId);
        return (Guid?)await command.ExecuteScalarAsync(ct);
    }

    public static async Task<decimal> AvailableAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid walletId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            "SELECT COALESCE(SUM(amount), 0) FROM ledger_entries WHERE wallet_id = @wallet AND bucket = 'AVAILABLE'", c, t);
        command.Parameters.AddWithValue("wallet", walletId);
        return (decimal)(await command.ExecuteScalarAsync(ct))!;
    }

    public static async Task HoldAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid walletId, Guid paymentId, decimal amount, string who, CancellationToken ct)
    {
        await ExecuteAsync(c, t, "INSERT INTO holds (id, wallet_id, payment_id, amount) VALUES (gen_random_uuid(), @wallet, @payment, @amount)",
            ct, ("wallet", walletId), ("payment", paymentId), ("amount", amount));
        await EntryAsync(c, t, walletId, paymentId, "HOLD", "AVAILABLE", -amount, who, "payment hold", ct);
        await EntryAsync(c, t, walletId, paymentId, "HOLD", "HELD", amount, who, "payment hold", ct);
    }

    /// <summary>Turns the hold into a final charge and credits the fee to PayLink's wallet.</summary>
    public static async Task CaptureAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid walletId, Guid paymentId, decimal total, decimal fee, string who, CancellationToken ct)
    {
        await CloseHoldAsync(c, t, paymentId, "CAPTURED", ct);
        await EntryAsync(c, t, walletId, paymentId, "CAPTURE", "HELD", -total, who, "biller confirmed", ct);
        if (fee == 0) return;

        await using var command = new NpgsqlCommand("SELECT id FROM wallets WHERE user_id IS NULL", c, t);
        var systemWallet = (Guid)(await command.ExecuteScalarAsync(ct))!;
        await EntryAsync(c, t, systemWallet, paymentId, "CAPTURE", "AVAILABLE", fee, who, "service fee income", ct);
    }

    public static async Task ReleaseAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid walletId, Guid paymentId, decimal total, string who, CancellationToken ct)
    {
        await CloseHoldAsync(c, t, paymentId, "RELEASED", ct);
        await EntryAsync(c, t, walletId, paymentId, "RELEASE", "HELD", -total, who, "payment failed", ct);
        await EntryAsync(c, t, walletId, paymentId, "RELEASE", "AVAILABLE", total, who, "payment failed", ct);
    }

    /// <summary>Credits an agent's commission to their available wallet balance (FR-17).</summary>
    public static async Task CreditCommissionAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid agentUserId, Guid paymentId, decimal commission, string who, CancellationToken ct)
    {
        if (commission <= 0m) return;

        Guid agentWallet;
        await using (var command = new NpgsqlCommand("SELECT id FROM wallets WHERE user_id = @user FOR UPDATE", c, t))
        {
            command.Parameters.AddWithValue("user", agentUserId);
            agentWallet = (Guid?)await command.ExecuteScalarAsync(ct)
                ?? throw new InvalidOperationException("Agent wallet was not found.");
        }

        await EntryAsync(c, t, agentWallet, paymentId, "COMMISSION", "AVAILABLE", commission, who, "agent payment commission", ct);
    }

    /// <summary>Returns the full paid total to the customer and reverses fee income on an approved FR-27 refund.</summary>
    public static async Task RefundCustomerAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid customerWalletId, Guid paymentId,
        decimal total, decimal fee, string who, string reason, CancellationToken ct)
    {
        await EntryAsync(c, t, customerWalletId, paymentId, "REFUND", "AVAILABLE", total, who, reason, ct);
        if (fee <= 0m) return;

        await using var command = new NpgsqlCommand("SELECT id FROM wallets WHERE user_id IS NULL", c, t);
        var systemWallet = (Guid)(await command.ExecuteScalarAsync(ct))!;
        await EntryAsync(c, t, systemWallet, paymentId, "REFUND", "AVAILABLE", -fee, who, "refund fee reversal", ct);
    }

    public static Task SetBlockedUntilAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid userId, DateTimeOffset? until, CancellationToken ct) =>
        ExecuteAsync(c, t, "UPDATE users SET blocked_until = @until WHERE id = @user", ct,
            ("user", userId), ("until", (object?)until?.ToUniversalTime() ?? DBNull.Value));

    /// <summary>After a support unblock, earlier payments no longer count towards the velocity rule (D-17).</summary>
    public static Task ResetVelocityWindowAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid userId, CancellationToken ct) =>
        ExecuteAsync(c, t, "UPDATE users SET velocity_reset_at = clock_timestamp() WHERE id = @user", ct, ("user", userId));

    private static Task CloseHoldAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid paymentId, string status, CancellationToken ct) =>
        ExecuteAsync(c, t, "UPDATE holds SET status = @status, updated_at = now() WHERE payment_id = @payment AND status = 'ACTIVE'",
            ct, ("status", status), ("payment", paymentId));

    private static async Task EntryAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid walletId, Guid paymentId,
        string type, string bucket, decimal amount, string who, string why, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync(c, t, """
            INSERT INTO ledger_entries (id, wallet_id, payment_id, type, bucket, amount, reason)
            VALUES (@id, @wallet, @payment, @type, @bucket, @amount, @why)
            """, ct, ("id", id), ("wallet", walletId), ("payment", paymentId), ("type", type), ("bucket", bucket), ("amount", amount), ("why", why));
        await AuditWriter.WriteAsync(c, t, who, $"LEDGER_{type}", "Wallet", walletId, why, ct, id);
    }

    private static async Task ExecuteAsync(NpgsqlConnection c, NpgsqlTransaction t, string sql, CancellationToken ct, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, c, t);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync(ct);
    }
}
