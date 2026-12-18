using Npgsql;
using NpgsqlTypes;

namespace PayLink.Api.Audit;

public sealed record AuditLogEntryResponse(
    Guid Id,
    string Who,
    string? ActorName,
    string? ActorRole,
    DateTimeOffset When,
    string Why,
    string Action,
    string EntityType,
    Guid EntityId,
    Guid? LedgerEntryId);

public sealed record AuditLogPageResponse(
    IReadOnlyList<AuditLogEntryResponse> Items,
    long TotalCount,
    int Limit,
    int Offset);

public sealed record DailyBillerStatsResponse(
    Guid BillerId,
    string BillerCode,
    string BillerName,
    long CompletedCount,
    decimal CompletedAmount,
    decimal FeesEarned,
    decimal CommissionsPaid,
    long FailedCount,
    long RejectedCount);

public sealed record DailyStatsResponse(
    DateOnly Date,
    long CompletedCount,
    decimal TotalPaymentsAmount,
    decimal TotalCollectedAmount,
    decimal FeesEarned,
    decimal CommissionsPaid,
    long FailedCount,
    long RejectedCount,
    long RefundsApprovedCount,
    decimal RefundsApprovedAmount,
    IReadOnlyList<DailyBillerStatsResponse> ByBiller);

/// <summary>
/// Read-only reporting over ledger_entries, payments, payment_events, and audit_logs (FR-28 & FR-25 audit viewing).
/// Totals are computed directly from ledger_entries and payment records so they always agree with wallet ledgers.
/// </summary>
public sealed class AdminReportingService(NpgsqlDataSource dataSource)
{
    public async Task<DailyStatsResponse> GetDailyStatsAsync(DateOnly date, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);

        long completedCount = 0, failedCount = 0, rejectedCount = 0, refundsApprovedCount = 0;
        decimal totalPaymentsAmount = 0m, totalCollectedAmount = 0m, feesEarned = 0m, commissionsPaid = 0m, refundsApprovedAmount = 0m;

        await using (var totalsCmd = new NpgsqlCommand("""
            WITH system_wallet AS (
                SELECT id FROM wallets WHERE user_id IS NULL LIMIT 1
            ),
            captured_today AS (
                SELECT p.id, p.amount, p.total_amount
                FROM ledger_entries le
                JOIN payments p ON p.id = le.payment_id
                WHERE le.type = 'CAPTURE'
                  AND le.bucket = 'HELD'
                  AND (le.created_at AT TIME ZONE 'Africa/Cairo')::date = @date
            )
            SELECT
                (SELECT count(*) FROM captured_today),
                (SELECT COALESCE(SUM(amount), 0) FROM captured_today),
                (SELECT COALESCE(SUM(total_amount), 0) FROM captured_today),
                (SELECT COALESCE(SUM(le.amount), 0)
                 FROM ledger_entries le, system_wallet sw
                 WHERE le.wallet_id = sw.id
                   AND le.type = 'CAPTURE'
                   AND le.bucket = 'AVAILABLE'
                   AND (le.created_at AT TIME ZONE 'Africa/Cairo')::date = @date),
                (SELECT COALESCE(SUM(le.amount), 0)
                 FROM ledger_entries le
                 WHERE le.type = 'COMMISSION'
                   AND le.bucket = 'AVAILABLE'
                   AND (le.created_at AT TIME ZONE 'Africa/Cairo')::date = @date),
                (SELECT count(DISTINCT e.payment_id)
                 FROM payment_events e
                 WHERE e.to_status = 'FAILED'
                   AND (e.occurred_at AT TIME ZONE 'Africa/Cairo')::date = @date),
                (SELECT count(DISTINCT e.payment_id)
                 FROM payment_events e
                 WHERE e.to_status = 'REJECTED'
                   AND (e.occurred_at AT TIME ZONE 'Africa/Cairo')::date = @date),
                (SELECT count(*)
                 FROM ledger_entries le, system_wallet sw
                 WHERE le.wallet_id <> sw.id
                   AND le.type = 'REFUND'
                   AND le.bucket = 'AVAILABLE'
                   AND le.amount > 0
                   AND (le.created_at AT TIME ZONE 'Africa/Cairo')::date = @date),
                (SELECT COALESCE(SUM(le.amount), 0)
                 FROM ledger_entries le, system_wallet sw
                 WHERE le.wallet_id <> sw.id
                   AND le.type = 'REFUND'
                   AND le.bucket = 'AVAILABLE'
                   AND le.amount > 0
                   AND (le.created_at AT TIME ZONE 'Africa/Cairo')::date = @date)
            """, connection))
        {
            totalsCmd.Parameters.AddWithValue("date", date);
            await using var r = await totalsCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                completedCount = r.GetInt64(0);
                totalPaymentsAmount = r.GetDecimal(1);
                totalCollectedAmount = r.GetDecimal(2);
                feesEarned = r.GetDecimal(3);
                commissionsPaid = r.GetDecimal(4);
                failedCount = r.GetInt64(5);
                rejectedCount = r.GetInt64(6);
                refundsApprovedCount = r.GetInt64(7);
                refundsApprovedAmount = r.GetDecimal(8);
            }
        }

        var byBiller = new List<DailyBillerStatsResponse>();
        await using (var billerCmd = new NpgsqlCommand("""
            WITH system_wallet AS (
                SELECT id FROM wallets WHERE user_id IS NULL LIMIT 1
            ),
            biller_captures AS (
                SELECT s.biller_id, count(DISTINCT p.id) AS cnt, COALESCE(SUM(p.amount), 0) AS amt
                FROM ledger_entries le
                JOIN payments p ON p.id = le.payment_id
                JOIN biller_services s ON s.id = p.service_id
                WHERE le.type = 'CAPTURE'
                  AND le.bucket = 'HELD'
                  AND (le.created_at AT TIME ZONE 'Africa/Cairo')::date = @date
                GROUP BY s.biller_id
            ),
            biller_fees AS (
                SELECT s.biller_id, COALESCE(SUM(le.amount), 0) AS fees
                FROM ledger_entries le
                JOIN payments p ON p.id = le.payment_id
                JOIN biller_services s ON s.id = p.service_id
                CROSS JOIN system_wallet sw
                WHERE le.wallet_id = sw.id
                  AND le.type = 'CAPTURE'
                  AND le.bucket = 'AVAILABLE'
                  AND (le.created_at AT TIME ZONE 'Africa/Cairo')::date = @date
                GROUP BY s.biller_id
            ),
            biller_commissions AS (
                SELECT s.biller_id, COALESCE(SUM(le.amount), 0) AS comms
                FROM ledger_entries le
                JOIN payments p ON p.id = le.payment_id
                JOIN biller_services s ON s.id = p.service_id
                WHERE le.type = 'COMMISSION'
                  AND le.bucket = 'AVAILABLE'
                  AND (le.created_at AT TIME ZONE 'Africa/Cairo')::date = @date
                GROUP BY s.biller_id
            ),
            biller_failures AS (
                SELECT s.biller_id,
                       count(DISTINCT e.payment_id) FILTER (WHERE e.to_status = 'FAILED') AS failed_cnt,
                       count(DISTINCT e.payment_id) FILTER (WHERE e.to_status = 'REJECTED') AS rejected_cnt
                FROM payment_events e
                JOIN payments p ON p.id = e.payment_id
                JOIN biller_services s ON s.id = p.service_id
                WHERE e.to_status IN ('FAILED', 'REJECTED')
                  AND (e.occurred_at AT TIME ZONE 'Africa/Cairo')::date = @date
                GROUP BY s.biller_id
            )
            SELECT b.id, b.code, b.name,
                   COALESCE(c.cnt, 0), COALESCE(c.amt, 0),
                   COALESCE(f.fees, 0), COALESCE(cm.comms, 0),
                   COALESCE(fl.failed_cnt, 0), COALESCE(fl.rejected_cnt, 0)
            FROM billers b
            LEFT JOIN biller_captures c ON c.biller_id = b.id
            LEFT JOIN biller_fees f ON f.biller_id = b.id
            LEFT JOIN biller_commissions cm ON cm.biller_id = b.id
            LEFT JOIN biller_failures fl ON fl.biller_id = b.id
            ORDER BY b.name
            """, connection))
        {
            billerCmd.Parameters.AddWithValue("date", date);
            await using var r = await billerCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                byBiller.Add(new DailyBillerStatsResponse(
                    r.GetGuid(0), r.GetString(1), r.GetString(2),
                    r.GetInt64(3), r.GetDecimal(4), r.GetDecimal(5), r.GetDecimal(6),
                    r.GetInt64(7), r.GetInt64(8)));
            }
        }

        return new DailyStatsResponse(
            date,
            completedCount,
            totalPaymentsAmount,
            totalCollectedAmount,
            feesEarned,
            commissionsPaid,
            failedCount,
            rejectedCount,
            refundsApprovedCount,
            refundsApprovedAmount,
            byBiller);
    }

    public async Task<AuditLogPageResponse> GetAuditLogsAsync(
        string? action, string? entityType, Guid? entityId, string? who, DateOnly? fromDate, DateOnly? toDate,
        string? search, int limit, int offset, CancellationToken ct)
    {
        limit = Math.Clamp(limit, 1, 200);
        offset = Math.Max(0, offset);

        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        static string? EscapeLike(string? s) => string.IsNullOrWhiteSpace(s)
            ? null
            : "%" + s.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

        var actionClean = Clean(action);
        var entityTypeClean = Clean(entityType);
        var whoPattern = EscapeLike(who);
        var searchPattern = EscapeLike(search);

        await using var connection = await dataSource.OpenConnectionAsync(ct);

        const string whereClause = """
            WHERE (@action::text IS NULL OR a.action = @action)
              AND (@entityType::text IS NULL OR a.entity_type = @entityType)
              AND (@entityId::uuid IS NULL OR a.entity_id = @entityId)
              AND (@whoPattern::text IS NULL OR a.who ILIKE @whoPattern OR COALESCE(u.email, '') ILIKE @whoPattern OR COALESCE(u.full_name, '') ILIKE @whoPattern)
              AND (@fromDate::date IS NULL OR (a."when" AT TIME ZONE 'Africa/Cairo')::date >= @fromDate)
              AND (@toDate::date IS NULL OR (a."when" AT TIME ZONE 'Africa/Cairo')::date <= @toDate)
              AND (@search::text IS NULL OR a.why ILIKE @search OR a.action ILIKE @search OR a.entity_type ILIKE @search
                   OR a.who ILIKE @search OR a.entity_id::text ILIKE @search OR COALESCE(u.email, '') ILIKE @search)
            """;

        void AddParams(NpgsqlCommand cmd)
        {
            cmd.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Text) { Value = (object?)actionClean ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("entityType", NpgsqlDbType.Text) { Value = (object?)entityTypeClean ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("entityId", NpgsqlDbType.Uuid) { Value = (object?)entityId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("whoPattern", NpgsqlDbType.Text) { Value = (object?)whoPattern ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("fromDate", NpgsqlDbType.Date) { Value = (object?)fromDate ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("toDate", NpgsqlDbType.Date) { Value = (object?)toDate ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("search", NpgsqlDbType.Text) { Value = (object?)searchPattern ?? DBNull.Value });
        }

        const string userJoin = """
            LEFT JOIN users u ON u.id = CASE
                WHEN a.who ~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$' THEN a.who::uuid
            END
            """;

        long totalCount;
        await using (var countCmd = new NpgsqlCommand($"""
            SELECT count(*)
            FROM audit_logs a
            {userJoin}
            {whereClause}
            """, connection))
        {
            AddParams(countCmd);
            totalCount = (long)(await countCmd.ExecuteScalarAsync(ct))!;
        }

        var items = new List<AuditLogEntryResponse>();
        await using (var cmd = new NpgsqlCommand($"""
            SELECT a.id, a.who, u.full_name, u.role, a."when", a.why, a.action, a.entity_type, a.entity_id, a.ledger_entry_id
            FROM audit_logs a
            {userJoin}
            {whereClause}
            ORDER BY a."when" DESC
            LIMIT @limit OFFSET @offset
            """, connection))
        {
            AddParams(cmd);
            cmd.Parameters.AddWithValue("limit", limit);
            cmd.Parameters.AddWithValue("offset", offset);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                items.Add(new AuditLogEntryResponse(
                    r.GetGuid(0), r.GetString(1),
                    r.IsDBNull(2) ? null : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.GetFieldValue<DateTimeOffset>(4),
                    r.GetString(5), r.GetString(6), r.GetString(7), r.GetGuid(8),
                    r.IsDBNull(9) ? null : r.GetGuid(9)));
        }

        return new AuditLogPageResponse(items, totalCount, limit, offset);
    }
}
