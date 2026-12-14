using Npgsql;

namespace PayLink.Api.Wallets;

public sealed class WalletService(NpgsqlDataSource dataSource)
{
    public async Task<CreateAccountResponse> CreateAccountAsync(CreateAccountRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.FullName) || string.IsNullOrWhiteSpace(request.PhoneNumber))
            throw new ArgumentException("Full name and phone number are required.");

        var userId = Guid.NewGuid();
        var walletId = Guid.NewGuid();

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var userCommand = new NpgsqlCommand("""
            INSERT INTO users (id, role, phone_number, full_name, verification_level)
            VALUES (@user_id, 'CUSTOMER', @phone, @name, 'BASIC');
            """, connection, transaction))
        {
            userCommand.Parameters.AddWithValue("user_id", userId);
            userCommand.Parameters.AddWithValue("phone", request.PhoneNumber.Trim());
            userCommand.Parameters.AddWithValue("name", request.FullName.Trim());
            await userCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var walletCommand = new NpgsqlCommand("""
            INSERT INTO wallets (id, user_id, currency) VALUES (@wallet_id, @user_id, 'EGP');
            """, connection, transaction))
        {
            walletCommand.Parameters.AddWithValue("wallet_id", walletId);
            walletCommand.Parameters.AddWithValue("user_id", userId);
            await walletCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new CreateAccountResponse(userId, walletId, "BASIC");
    }

    public async Task<WalletBalanceResponse?> GetBalanceAsync(Guid walletId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT w.id, w.user_id, w.currency,
                   COALESCE(SUM(le.amount) FILTER (WHERE le.bucket = 'AVAILABLE'), 0)::numeric(19,2) AS available,
                   COALESCE(SUM(le.amount) FILTER (WHERE le.bucket = 'HELD'), 0)::numeric(19,2) AS held
            FROM wallets w
            LEFT JOIN ledger_entries le ON le.wallet_id = w.id
            WHERE w.id = @wallet_id AND w.user_id IS NOT NULL
            GROUP BY w.id, w.user_id, w.currency;
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("wallet_id", walletId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;

        return new WalletBalanceResponse(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
            reader.GetDecimal(3), reader.GetDecimal(4));
    }

    public async Task<TopUpResponse> TopUpAsync(Guid walletId, TopUpRequest request, CancellationToken cancellationToken)
    {
        if (!MoneyAmount.IsValidTopUp(request.Amount))
            throw new ArgumentException("Top-up amount must be greater than zero.");
        if (decimal.Round(request.Amount, 2) != request.Amount)
            throw new ArgumentException("Top-up amount must have no more than two decimal places.");
        if (request.Method is not ("SIMULATED_CARD" or "AGENT_CASH"))
            throw new ArgumentException("Method must be SIMULATED_CARD or AGENT_CASH.");
        if (request.Method == "AGENT_CASH" && request.AgentId is null)
            throw new ArgumentException("AgentId is required for agent cash top-ups.");

        var entryId = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        // Locking the wallet serializes concurrent money movements for this wallet.
        await using (var lockCommand = new NpgsqlCommand(
            "SELECT id FROM wallets WHERE id = @wallet_id AND user_id IS NOT NULL FOR UPDATE;", connection, transaction))
        {
            lockCommand.Parameters.AddWithValue("wallet_id", walletId);
            var found = await lockCommand.ExecuteScalarAsync(cancellationToken);
            if (found is null) throw new KeyNotFoundException("Wallet was not found.");
        }

        await using (var insertCommand = new NpgsqlCommand("""
            INSERT INTO ledger_entries (id, wallet_id, type, bucket, amount, reason, created_at, actor_user_id)
            VALUES (@id, @wallet_id, 'TOP_UP', 'AVAILABLE', @amount, @reason, now(), @actor_user_id);
            """, connection, transaction))
        {
            insertCommand.Parameters.AddWithValue("id", entryId);
            insertCommand.Parameters.AddWithValue("wallet_id", walletId);
            insertCommand.Parameters.AddWithValue("amount", request.Amount);
            insertCommand.Parameters.AddWithValue("reason", request.Method);
            insertCommand.Parameters.AddWithValue("actor_user_id", (object?)request.AgentId ?? DBNull.Value);
            await insertCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var auditCommand = new NpgsqlCommand("""
            INSERT INTO audit_logs (id, who, "when", why, action, entity_type, entity_id, ledger_entry_id)
            VALUES (@id, @who, now(), @why, 'WALLET_TOP_UP', 'Wallet', @wallet_id, @entry_id);
            """, connection, transaction))
        {
            auditCommand.Parameters.AddWithValue("id", Guid.NewGuid());
            auditCommand.Parameters.AddWithValue("who", request.AgentId?.ToString() ?? "SYSTEM_SIMULATED_CARD");
            auditCommand.Parameters.AddWithValue("why", request.Method);
            auditCommand.Parameters.AddWithValue("wallet_id", walletId);
            auditCommand.Parameters.AddWithValue("entry_id", entryId);
            await auditCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var balanceCommand = new NpgsqlCommand("""
            SELECT COALESCE(SUM(amount) FILTER (WHERE bucket = 'AVAILABLE'), 0),
                   COALESCE(SUM(amount) FILTER (WHERE bucket = 'HELD'), 0)
            FROM ledger_entries WHERE wallet_id = @wallet_id;
            """, connection, transaction);
        balanceCommand.Parameters.AddWithValue("wallet_id", walletId);
        await using var reader = await balanceCommand.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var available = reader.GetDecimal(0);
        var held = reader.GetDecimal(1);
        await reader.CloseAsync();

        await transaction.CommitAsync(cancellationToken);
        return new TopUpResponse(entryId, walletId, request.Amount, "EGP", available, held, "TOP_UP");
    }

    public async Task<IReadOnlyList<LedgerEntryResponse>?> GetLedgerAsync(Guid walletId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using (var exists = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM wallets WHERE id = @id AND user_id IS NOT NULL);", connection))
        {
            exists.Parameters.AddWithValue("id", walletId);
            if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken) ?? false)) return null;
        }

        const string sql = """
            SELECT id, type, bucket, amount, reason, created_at
            FROM ledger_entries WHERE wallet_id = @wallet_id ORDER BY created_at DESC;
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("wallet_id", walletId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var entries = new List<LedgerEntryResponse>();
        while (await reader.ReadAsync(cancellationToken))
            entries.Add(new LedgerEntryResponse(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                reader.GetDecimal(3), reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5)));
        return entries;
    }
}
