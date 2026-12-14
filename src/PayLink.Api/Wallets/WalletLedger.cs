using Npgsql;

namespace PayLink.Api.Wallets;

/// <summary>
/// Hold, release and capture as append-only ledger entries. Every method joins the caller's
/// transaction, so money and payment state commit together.
/// </summary>
public sealed class WalletLedger
{
    public static readonly Guid PayLinkWalletId = new("00000000-0000-0000-0000-000000000001");

    /// <summary>The caller must hold the lock on the wallet row (see LockWalletAsync).</summary>
    public async Task<bool> TryHoldAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid walletId, Guid paymentId, decimal total, string who, CancellationToken cancellationToken)
    {
        await using (var balance = new NpgsqlCommand(
            "SELECT COALESCE(SUM(amount), 0) FROM ledger_entries WHERE wallet_id = @wallet AND bucket = 'AVAILABLE';",
            connection, transaction))
        {
            balance.Parameters.AddWithValue("wallet", walletId);
            if ((decimal)(await balance.ExecuteScalarAsync(cancellationToken))! < total) return false;
        }

        await using (var hold = new NpgsqlCommand(
            "INSERT INTO holds (payment_id, wallet_id, amount) VALUES (@payment, @wallet, @amount);",
            connection, transaction))
        {
            hold.Parameters.AddWithValue("payment", paymentId);
            hold.Parameters.AddWithValue("wallet", walletId);
            hold.Parameters.AddWithValue("amount", total);
            await hold.ExecuteNonQueryAsync(cancellationToken);
        }

        var entry = new Entry(connection, transaction, paymentId, "HOLD", who, "payment hold");
        await entry.AddAsync(walletId, "AVAILABLE", -total, cancellationToken);
        await entry.AddAsync(walletId, "HELD", total, cancellationToken);
        return true;
    }

    public static async Task LockWalletAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid walletId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT id FROM wallets WHERE id = @wallet FOR UPDATE;", connection, transaction);
        command.Parameters.AddWithValue("wallet", walletId);
        await command.ExecuteScalarAsync(cancellationToken);
    }

    /// <summary>Returns false, moving nothing, if the hold was already released or captured.</summary>
    public async Task<bool> ReleaseAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid paymentId, string who, string why, CancellationToken cancellationToken)
    {
        var hold = await CloseHoldAsync(connection, transaction, paymentId, "RELEASED", cancellationToken);
        if (hold is null) return false;

        var entry = new Entry(connection, transaction, paymentId, "RELEASE", who, why);
        await entry.AddAsync(hold.Value.WalletId, "HELD", -hold.Value.Amount, cancellationToken);
        await entry.AddAsync(hold.Value.WalletId, "AVAILABLE", hold.Value.Amount, cancellationToken);
        return true;
    }

    /// <summary>
    /// Turns the hold into a charge, credits the fee to PayLink and pays the agent's commission out of it.
    /// Returns false, moving nothing, if the hold was already released or captured.
    /// </summary>
    public async Task<bool> CaptureAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid paymentId, decimal fee, Guid? agentWalletId, decimal commission, string who, string why,
        CancellationToken cancellationToken)
    {
        var hold = await CloseHoldAsync(connection, transaction, paymentId, "CAPTURED", cancellationToken);
        if (hold is null) return false;

        var capture = new Entry(connection, transaction, paymentId, "CAPTURE", who, why);
        await capture.AddAsync(hold.Value.WalletId, "HELD", -hold.Value.Amount, cancellationToken);
        if (fee > 0) await capture.AddAsync(PayLinkWalletId, "AVAILABLE", fee, cancellationToken);

        if (agentWalletId is { } agent && commission > 0)
        {
            var paid = new Entry(connection, transaction, paymentId, "COMMISSION", who, "agent commission");
            await paid.AddAsync(PayLinkWalletId, "AVAILABLE", -commission, cancellationToken);
            await paid.AddAsync(agent, "AVAILABLE", commission, cancellationToken);
        }

        return true;
    }

    private static async Task<(Guid WalletId, decimal Amount)?> CloseHoldAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, Guid paymentId, string status, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE holds SET status = @status WHERE payment_id = @payment AND status = 'ACTIVE'
            RETURNING wallet_id, amount;
            """, connection, transaction);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("payment", paymentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? (reader.GetGuid(0), reader.GetDecimal(1)) : null;
    }

    private sealed record Entry(NpgsqlConnection Connection, NpgsqlTransaction Transaction,
        Guid PaymentId, string Type, string Who, string Why)
    {
        // Ledger entry and audit row are written together (brief: 100% of money movements audited).
        public async Task AddAsync(Guid walletId, string bucket, decimal amount, CancellationToken cancellationToken)
        {
            var id = Guid.NewGuid();
            await using var command = new NpgsqlCommand("""
                INSERT INTO ledger_entries (id, wallet_id, payment_id, type, bucket, amount, reason)
                VALUES (@id, @wallet, @payment, @type, @bucket, @amount, @why);
                INSERT INTO audit_logs (id, who, why, action, entity_type, entity_id, ledger_entry_id)
                VALUES (@audit, @who, @why, @action, 'Payment', @payment, @id);
                """, Connection, Transaction);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("wallet", walletId);
            command.Parameters.AddWithValue("payment", PaymentId);
            command.Parameters.AddWithValue("type", Type);
            command.Parameters.AddWithValue("bucket", bucket);
            command.Parameters.AddWithValue("amount", amount);
            command.Parameters.AddWithValue("why", Why);
            command.Parameters.AddWithValue("audit", Guid.NewGuid());
            command.Parameters.AddWithValue("who", Who);
            command.Parameters.AddWithValue("action", $"LEDGER_{Type}");
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
