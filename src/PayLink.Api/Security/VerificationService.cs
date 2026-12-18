using Npgsql;
using PayLink.Api.Audit;

namespace PayLink.Api.Security;

public sealed record CustomerResponse(Guid Id, string? Email, string FullName, string? PhoneNumber, string VerificationLevel,
    string Status, DateTimeOffset? BlockedUntil, Guid? WalletId, DateTimeOffset CreatedAt);
public sealed record VerificationRequestResponse(Guid Id, Guid UserId, string? CustomerEmail, string CustomerName, string Status, string? Note,
    string? DecisionReason, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt);
public sealed record VerificationNoteRequest(string? Note);
public sealed record VerificationDecisionRequest(string? Reason);
public sealed record SetVerificationRequest(string? Level, string? Reason);

/// <summary>
/// FR-2: Basic -> Verified. A customer can only ask; the level changes only through an admin decision, and the
/// payment limits are always read from the stored level (never from a request).
/// </summary>
public sealed class VerificationService(NpgsqlDataSource dataSource)
{
    private const string CustomerSelect = """
        SELECT u.id, u.email, u.full_name, u.phone_number, u.verification_level, u.status, u.blocked_until, w.id, u.created_at
        FROM users u LEFT JOIN wallets w ON w.user_id = u.id WHERE u.role = 'CUSTOMER'
        """;

    public async Task<IReadOnlyList<CustomerResponse>> SearchCustomersAsync(string? search, int limit, CancellationToken ct)
    {
        limit = Math.Clamp(limit, 1, 200);
        var pattern = string.IsNullOrWhiteSpace(search) ? null : "%" + search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand(CustomerSelect +
            " AND (@p::text IS NULL OR u.email ILIKE @p OR u.full_name ILIKE @p OR u.phone_number ILIKE @p) ORDER BY u.created_at DESC LIMIT @limit", connection);
        command.Parameters.AddWithValue("p", (object?)pattern ?? DBNull.Value);
        command.Parameters.AddWithValue("limit", limit);
        return await ReadCustomersAsync(command, ct);
    }

    public async Task<CustomerResponse?> GetCustomerAsync(Guid id, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand(CustomerSelect + " AND u.id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        return (await ReadCustomersAsync(command, ct)).FirstOrDefault();
    }

    private static async Task<IReadOnlyList<CustomerResponse>> ReadCustomersAsync(NpgsqlCommand command, CancellationToken ct)
    {
        await using var r = await command.ExecuteReaderAsync(ct);
        var list = new List<CustomerResponse>();
        while (await r.ReadAsync(ct))
            list.Add(new CustomerResponse(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6), r.IsDBNull(7) ? null : r.GetGuid(7),
                r.GetFieldValue<DateTimeOffset>(8)));
        return list;
    }

    public async Task<VerificationRequestResponse> RequestAsync(Guid customerId, string? note, CancellationToken ct)
    {
        if (note is { Length: > 240 }) throw new AuthException(400, "Note must be at most 240 characters.");
        var id = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var level = new NpgsqlCommand("SELECT verification_level FROM users WHERE id = @id AND role = 'CUSTOMER' FOR UPDATE", connection, transaction))
        {
            level.Parameters.AddWithValue("id", customerId);
            var current = await level.ExecuteScalarAsync(ct) as string ?? throw new AuthException(403, "Only customers can request verification.");
            if (current == "VERIFIED") throw new AuthException(409, "This account is already Verified.");
        }
        try
        {
            await using var insert = new NpgsqlCommand("INSERT INTO verification_requests (id, user_id, note) VALUES (@id, @u, @note)", connection, transaction);
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("u", customerId);
            insert.Parameters.AddWithValue("note", (object?)note?.Trim() ?? DBNull.Value);
            await insert.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException e) when (e.SqlState == "23505")
        {
            throw new AuthException(409, "A verification request is already pending.");
        }
        await AuditWriter.WriteAsync(connection, transaction, customerId.ToString(), "VERIFICATION_REQUESTED", "User", customerId, note?.Trim() ?? "no note", ct);
        await transaction.CommitAsync(ct);
        return (await ListAsync(null, customerId, ct)).First(v => v.Id == id);
    }

    public async Task<IReadOnlyList<VerificationRequestResponse>> ListAsync(string? status, Guid? customerId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT v.id, v.user_id, u.email, u.full_name, v.status, v.note, v.decision_reason, v.created_at, v.decided_at
            FROM verification_requests v JOIN users u ON u.id = v.user_id
            WHERE (@status::text IS NULL OR v.status = @status) AND (@uid::uuid IS NULL OR v.user_id = @uid)
            ORDER BY v.created_at DESC LIMIT 200
            """, connection);
        command.Parameters.AddWithValue("status", (object?)status?.ToUpperInvariant() ?? DBNull.Value);
        command.Parameters.Add(new NpgsqlParameter("uid", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)customerId ?? DBNull.Value });
        await using var r = await command.ExecuteReaderAsync(ct);
        var list = new List<VerificationRequestResponse>();
        while (await r.ReadAsync(ct))
            list.Add(new VerificationRequestResponse(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.GetFieldValue<DateTimeOffset>(7),
                r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8)));
        return list;
    }

    public async Task DecideAsync(Guid adminId, Guid requestId, bool approve, string? reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 240) throw new AuthException(400, "A reason (at most 240 characters) is required.");
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        Guid userId;
        await using (var select = new NpgsqlCommand("SELECT user_id, status FROM verification_requests WHERE id = @id FOR UPDATE", connection, transaction))
        {
            select.Parameters.AddWithValue("id", requestId);
            await using var r = await select.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new AuthException(404, "Verification request was not found.");
            if (r.GetString(1) != "PENDING") throw new AuthException(409, "This request has already been decided.");
            userId = r.GetGuid(0);
        }
        await using (var update = new NpgsqlCommand("""
            UPDATE verification_requests SET status = @s, decided_by = @admin, decision_reason = @reason, decided_at = now() WHERE id = @id
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("id", requestId);
            update.Parameters.AddWithValue("s", approve ? "APPROVED" : "REJECTED");
            update.Parameters.AddWithValue("admin", adminId);
            update.Parameters.AddWithValue("reason", reason.Trim());
            await update.ExecuteNonQueryAsync(ct);
        }
        if (approve) await ChangeLevelAsync(connection, transaction, adminId, userId, "VERIFIED", reason.Trim(), ct);
        else await AuditWriter.WriteAsync(connection, transaction, adminId.ToString(), "VERIFICATION_REJECTED", "User", userId, reason.Trim(), ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Direct admin change in either direction (for example a downgrade after a compliance review).</summary>
    public async Task SetLevelAsync(Guid adminId, Guid customerId, SetVerificationRequest request, CancellationToken ct)
    {
        var level = request.Level?.Trim().ToUpperInvariant();
        if (level is not ("BASIC" or "VERIFIED")) throw new AuthException(400, "Level must be BASIC or VERIFIED.");
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 240) throw new AuthException(400, "A reason (at most 240 characters) is required.");
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await ChangeLevelAsync(connection, transaction, adminId, customerId, level, request.Reason.Trim(), ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task ChangeLevelAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid adminId, Guid customerId, string level, string reason, CancellationToken ct)
    {
        string? old;
        await using (var select = new NpgsqlCommand("SELECT verification_level FROM users WHERE id = @id AND role = 'CUSTOMER' FOR UPDATE", connection, transaction))
        {
            select.Parameters.AddWithValue("id", customerId);
            old = await select.ExecuteScalarAsync(ct) as string ?? throw new AuthException(404, "Customer was not found.");
        }
        if (old == level) return;
        await using (var update = new NpgsqlCommand("UPDATE users SET verification_level = @l, updated_at = now() WHERE id = @id", connection, transaction))
        {
            update.Parameters.AddWithValue("id", customerId);
            update.Parameters.AddWithValue("l", level);
            await update.ExecuteNonQueryAsync(ct);
        }
        await AuditWriter.WriteAsync(connection, transaction, adminId.ToString(), "VERIFICATION_LEVEL_CHANGED", "User", customerId, $"{old} -> {level}: {reason}", ct);
    }
}
