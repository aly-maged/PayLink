using Npgsql;
using NpgsqlTypes;
using PayLink.Api.Audit;
using PayLink.Api.Messaging;
using PayLink.Api.Notifications;
using PayLink.Api.Wallets;

namespace PayLink.Api.Payments;

public sealed record CreateRefundRequest(string? Reason);

public sealed record RefundDecisionRequest(string? Reason);

public sealed record RefundResponse(
    Guid Id,
    Guid PaymentId,
    string PaymentReference,
    Guid CustomerId,
    string CustomerName,
    string? CustomerEmail,
    string ServiceName,
    string Type,
    string Status,
    decimal Amount,
    string? RequestReason,
    Guid? DecidedBy,
    string? DecisionReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DecidedAt);

/// <summary>FR-27 (D-01): Customers request refunds on COMPLETED payments; support approves or declines without altering payment state.</summary>
public sealed class RefundService(NpgsqlDataSource dataSource, IConfiguration configuration)
{
    private const string SelectSql = """
        SELECT r.id, r.payment_id, p.reference, p.customer_id, u.full_name, u.email, b.name || ' · ' || s.name,
               r.type, r.status, r.amount, r.request_reason, r.decided_by, r.decision_reason, r.created_at, r.decided_at
        FROM refunds r
        JOIN payments p ON p.id = r.payment_id
        JOIN users u ON u.id = p.customer_id
        JOIN biller_services s ON s.id = p.service_id
        JOIN billers b ON b.id = s.biller_id
        """;

    public async Task<RefundResponse> RequestAsync(Guid customerId, Guid paymentId, CreateRefundRequest request, CancellationToken ct)
    {
        var reason = ValidateReason(request.Reason, "A refund reason (1–240 characters) is required.");
        var refundId = Guid.NewGuid();

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        string paymentStatus;
        decimal total;
        await using (var select = new NpgsqlCommand(
            "SELECT customer_id, status, total_amount FROM payments WHERE id = @id FOR UPDATE", connection, transaction))
        {
            select.Parameters.AddWithValue("id", paymentId);
            await using var r = await select.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct) || r.GetGuid(0) != customerId)
                throw new PaymentRequestException(404, "Payment was not found.");
            paymentStatus = r.GetString(1);
            total = r.GetDecimal(2);
        }

        if (paymentStatus != "COMPLETED")
            throw new PaymentRequestException(422,
                "Only completed payments are eligible for a refund request. Failed payments are refunded automatically, and Unknown payments cannot be refunded automatically.");

        try
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO refunds (id, payment_id, type, status, amount, request_reason)
                VALUES (@id, @payment, 'CUSTOMER_REQUEST', 'PENDING', @amount, @reason)
                """, connection, transaction);
            insert.Parameters.AddWithValue("id", refundId);
            insert.Parameters.AddWithValue("payment", paymentId);
            insert.Parameters.AddWithValue("amount", total);
            insert.Parameters.AddWithValue("reason", reason);
            await insert.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException e) when (e.SqlState == "23505")
        {
            throw new PaymentRequestException(409, "A refund request for this payment is already pending or approved.");
        }

        await using (var ev = new NpgsqlCommand("""
            INSERT INTO payment_events (id, payment_id, event_type, from_status, to_status, detail, occurred_at)
            VALUES (gen_random_uuid(), @payment, 'REFUND_REQUESTED', 'COMPLETED', 'COMPLETED', @detail, clock_timestamp())
            """, connection, transaction))
        {
            ev.Parameters.AddWithValue("payment", paymentId);
            ev.Parameters.AddWithValue("detail", reason);
            await ev.ExecuteNonQueryAsync(ct);
        }

        await AuditWriter.WriteAsync(connection, transaction, customerId.ToString(), "REFUND_REQUESTED", "Refund", refundId, reason, ct);
        await transaction.CommitAsync(ct);

        return (await GetByIdAsync(refundId, ct))!;
    }

    public async Task<RefundResponse> DecideAsync(Guid supportId, Guid refundId, bool approve, RefundDecisionRequest request, CancellationToken ct)
    {
        var reason = ValidateReason(request.Reason, "A decision reason (1–240 characters) is required.");

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        Guid paymentId, walletId;
        string type, status;
        decimal amount, feeAmount;

        await using (var select = new NpgsqlCommand("""
            SELECT r.payment_id, r.type, r.status, r.amount, p.fee_amount, w.id
            FROM refunds r
            JOIN payments p ON p.id = r.payment_id
            JOIN wallets w ON w.user_id = p.customer_id
            WHERE r.id = @id
            FOR UPDATE OF r, p, w
            """, connection, transaction))
        {
            select.Parameters.AddWithValue("id", refundId);
            await using var r = await select.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                throw new PaymentRequestException(404, "Refund request was not found.");
            (paymentId, type, status, amount, feeAmount, walletId) = (
                r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetDecimal(4), r.GetGuid(5));
        }

        if (type != "CUSTOMER_REQUEST")
            throw new PaymentRequestException(404, "Refund request was not found.");
        if (status != "PENDING")
            throw new PaymentRequestException(409, "This refund request has already been decided.");

        var nextStatus = approve ? "APPROVED" : "DECLINED";
        await using (var update = new NpgsqlCommand("""
            UPDATE refunds SET status = @status, decided_by = @support, decision_reason = @reason, decided_at = now()
            WHERE id = @id
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("id", refundId);
            update.Parameters.AddWithValue("status", nextStatus);
            update.Parameters.AddWithValue("support", supportId);
            update.Parameters.AddWithValue("reason", reason);
            await update.ExecuteNonQueryAsync(ct);
        }

        if (approve)
        {
            await WalletLedger.RefundCustomerAsync(connection, transaction, walletId, paymentId, amount, feeAmount,
                supportId.ToString(), $"approved refund: {reason}", ct);
        }

        var eventType = approve ? "REFUND_APPROVED" : "REFUND_DECLINED";
        await using (var ev = new NpgsqlCommand("""
            INSERT INTO payment_events (id, payment_id, event_type, from_status, to_status, detail, occurred_at)
            VALUES (gen_random_uuid(), @payment, @type, 'COMPLETED', 'COMPLETED', @detail, clock_timestamp())
            """, connection, transaction))
        {
            ev.Parameters.AddWithValue("payment", paymentId);
            ev.Parameters.AddWithValue("type", eventType);
            ev.Parameters.AddWithValue("detail", reason);
            await ev.ExecuteNonQueryAsync(ct);
        }

        await AuditWriter.WriteAsync(connection, transaction, supportId.ToString(), eventType, "Refund", refundId, reason, ct);
        await NotificationOutbox.EnqueueAsync(connection, transaction, paymentId,
            approve ? NotificationOutbox.RefundApproved : NotificationOutbox.RefundDeclined,
            MessagingSettings.Enabled(configuration), ct);

        await transaction.CommitAsync(ct);
        return (await GetByIdAsync(refundId, ct))!;
    }

    public async Task<IReadOnlyList<RefundResponse>> ListForCustomerAsync(Guid customerId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(
            SelectSql + " WHERE p.customer_id = @customer AND r.type = 'CUSTOMER_REQUEST' ORDER BY r.created_at DESC LIMIT 100",
            connection);
        cmd.Parameters.AddWithValue("customer", customerId);
        return await ReadListAsync(cmd, ct);
    }

    public async Task<IReadOnlyList<RefundResponse>> ListForSupportAsync(string? status, CancellationToken ct)
    {
        var normalized = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        if (normalized is not null and not ("PENDING" or "APPROVED" or "DECLINED"))
            throw new PaymentRequestException(400, "Status must be PENDING, APPROVED, or DECLINED.");

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(
            SelectSql + " WHERE r.type = 'CUSTOMER_REQUEST' AND (@status::text IS NULL OR r.status = @status) ORDER BY r.created_at DESC LIMIT 200",
            connection);
        cmd.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = (object?)normalized ?? DBNull.Value });
        return await ReadListAsync(cmd, ct);
    }

    private async Task<RefundResponse?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(SelectSql + " WHERE r.id = @id", connection);
        cmd.Parameters.AddWithValue("id", id);
        return (await ReadListAsync(cmd, ct)).FirstOrDefault();
    }

    private static async Task<IReadOnlyList<RefundResponse>> ReadListAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<RefundResponse>();
        while (await r.ReadAsync(ct))
            list.Add(new RefundResponse(
                r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetGuid(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetDecimal(9),
                r.IsDBNull(10) ? null : r.GetString(10),
                r.IsDBNull(11) ? null : r.GetGuid(11),
                r.IsDBNull(12) ? null : r.GetString(12),
                r.GetFieldValue<DateTimeOffset>(13),
                r.IsDBNull(14) ? null : r.GetFieldValue<DateTimeOffset>(14)));
        return list;
    }

    private static string ValidateReason(string? reason, string message)
    {
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 240)
            throw new PaymentRequestException(400, message);
        return trimmed;
    }
}
