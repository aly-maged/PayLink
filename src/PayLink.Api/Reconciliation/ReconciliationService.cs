using Npgsql;
using NpgsqlTypes;
using PayLink.Api.Audit;
using PayLink.Api.Messaging;

namespace PayLink.Api.Reconciliation;

public sealed record SubmitResult(int StatusCode, Guid? RunId, string? Status, IReadOnlyList<string> Errors);

public sealed record DiscrepancyResponse(string Reference, string Type, Guid? PaymentId, decimal? FileAmount,
    decimal? PayLinkAmount, string? FileStatus, string? PayLinkStatus, string ReviewStatus);

public sealed record ReconciliationReport(Guid Id, string Biller, DateOnly BusinessDate, string Status,
    DateTimeOffset SubmittedAt, DateTimeOffset? CompletedAt, int TotalRecords, int? MatchedRecords,
    string? Error, IReadOnlyList<DiscrepancyResponse> Discrepancies);

/// <summary>
/// Compares a biller's settlement file with PayLink's payments. It only reads payments: no payment, hold,
/// ledger entry or refund is ever changed here. Differences are stored for support to review.
/// </summary>
public sealed class ReconciliationService(NpgsqlDataSource dataSource, IConfiguration configuration)
{
    public const string Consumer = "reconciliation";
    public const string SubmittedEvent = "settlement.submitted";

    public async Task<SubmitResult> SubmitAsync(Guid actorId, string billerCode, DateOnly businessDate, byte[] content, CancellationToken ct)
    {
        var parsed = SettlementCsv.Parse(content);
        if (parsed.Errors.Count > 0) return new SubmitResult(400, null, null, parsed.Errors);

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        Guid billerId;
        await using (var find = new NpgsqlCommand("SELECT id FROM billers WHERE code = @code", connection, transaction))
        {
            find.Parameters.AddWithValue("code", billerCode.ToUpperInvariant());
            if (await find.ExecuteScalarAsync(ct) is not Guid found)
                return new SubmitResult(404, null, null, ["Biller was not found."]);
            billerId = found;
        }

        var runId = Guid.NewGuid();
        int inserted;
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO settlement_files (id, biller_id, business_date, file_sha256, record_count, submitted_by)
            VALUES (@id, @biller, @date, @sha, @count, @actor)
            ON CONFLICT (biller_id, file_sha256) DO NOTHING
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", runId);
            insert.Parameters.AddWithValue("biller", billerId);
            insert.Parameters.AddWithValue("date", businessDate);
            insert.Parameters.AddWithValue("sha", parsed.Sha256);
            insert.Parameters.AddWithValue("count", parsed.Rows.Count);
            insert.Parameters.AddWithValue("actor", actorId);
            inserted = await insert.ExecuteNonQueryAsync(ct);
        }

        if (inserted == 0)
        {
            string status;
            await using (var existing = new NpgsqlCommand(
                "SELECT id, status FROM settlement_files WHERE biller_id = @biller AND file_sha256 = @sha FOR UPDATE", connection, transaction))
            {
                existing.Parameters.AddWithValue("biller", billerId);
                existing.Parameters.AddWithValue("sha", parsed.Sha256);
                await using var reader = await existing.ExecuteReaderAsync(ct);
                await reader.ReadAsync(ct);
                (runId, status) = (reader.GetGuid(0), reader.GetString(1));
            }

            if (status != "FAILED")
                return new SubmitResult(409, runId, status, ["This file has already been submitted."]);

            // A run that could not be processed may be started again by sending the same file.
            await using var retry = new NpgsqlCommand(
                "UPDATE settlement_files SET status = 'PENDING', last_error = NULL WHERE id = @id", connection, transaction);
            retry.Parameters.AddWithValue("id", runId);
            await retry.ExecuteNonQueryAsync(ct);
        }
        else
        {
            await using var records = new NpgsqlCommand("""
                INSERT INTO settlement_records (id, settlement_file_id, line_number, payment_reference, amount, status)
                SELECT gen_random_uuid(), @file, r.line_number, r.reference, r.amount, r.status
                FROM unnest(@lines, @references, @amounts, @statuses) AS r(line_number, reference, amount, status)
                """, connection, transaction);
            records.Parameters.AddWithValue("file", runId);
            records.Parameters.AddWithValue("lines", parsed.Rows.Select(r => r.Line).ToArray());
            records.Parameters.AddWithValue("references", parsed.Rows.Select(r => r.Reference).ToArray());
            records.Parameters.AddWithValue("amounts", parsed.Rows.Select(r => r.Amount).ToArray());
            records.Parameters.AddWithValue("statuses", parsed.Rows.Select(r => r.Status).ToArray());
            await records.ExecuteNonQueryAsync(ct);
        }

        if (MessagingSettings.Enabled(configuration))
            await Outbox.AddAsync(connection, transaction, SubmittedEvent, new { runId }, ct);
        await AuditWriter.WriteAsync(connection, transaction, actorId.ToString(), "SETTLEMENT_SUBMITTED",
            "SettlementFile", runId, $"{billerCode.ToUpperInvariant()} {businessDate:yyyy-MM-dd}", ct);
        await transaction.CommitAsync(ct);
        return new SubmitResult(202, runId, "PENDING", []);
    }

    /// <summary>
    /// Safe to call any number of times: the run is locked, a completed run is left alone, and the
    /// differences, the run status and the processed message commit together.
    /// </summary>
    public async Task ProcessAsync(Guid runId, Guid? messageId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        if (messageId is { } id && !await Inbox.TryClaimAsync(connection, transaction, Consumer, id, ct)) return;

        Guid billerId;
        DateOnly businessDate;
        await using (var run = new NpgsqlCommand(
            "SELECT biller_id, business_date, status FROM settlement_files WHERE id = @id FOR UPDATE", connection, transaction))
        {
            run.Parameters.AddWithValue("id", runId);
            await using var reader = await run.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct) || reader.GetString(2) == "COMPLETED") return;
            (billerId, businessDate) = (reader.GetGuid(0), reader.GetFieldValue<DateOnly>(1));
        }

        var items = new List<(string Reference, string Type, Guid? PaymentId, decimal? FileAmount, decimal? Amount, string? FileStatus, string? Status)>();
        var matched = 0;
        await using (var compare = new NpgsqlCommand("""
            SELECT r.payment_reference, r.amount, r.status, p.id, p.amount, p.status
            FROM settlement_records r
            LEFT JOIN (payments p JOIN biller_services s ON s.id = p.service_id AND s.biller_id = @biller)
                ON p.reference = r.payment_reference
            WHERE r.settlement_file_id = @file
            ORDER BY r.line_number
            """, connection, transaction))
        {
            compare.Parameters.AddWithValue("biller", billerId);
            compare.Parameters.AddWithValue("file", runId);
            await using var reader = await compare.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var (reference, fileAmount, fileStatus) = (reader.GetString(0), reader.GetDecimal(1), reader.GetString(2));
                Guid? paymentId = reader.IsDBNull(3) ? null : reader.GetGuid(3);
                decimal? amount = reader.IsDBNull(4) ? null : reader.GetDecimal(4);
                var status = reader.IsDBNull(5) ? null : reader.GetString(5);
                var differences = ReconciliationRules.Compare(fileStatus, fileAmount, status, amount).ToList();
                if (differences.Count == 0) matched++;
                foreach (var type in differences)
                    items.Add((reference, type, paymentId, fileAmount, amount, fileStatus, status));
            }
        }

        // Payments PayLink completed on the business date (Cairo time) that the biller did not list.
        await using (var missing = new NpgsqlCommand("""
            SELECT p.reference, p.id, p.amount
            FROM payments p JOIN biller_services s ON s.id = p.service_id
            WHERE s.biller_id = @biller AND p.status = 'COMPLETED'
              AND EXISTS (SELECT 1 FROM payment_events e WHERE e.payment_id = p.id AND e.to_status = 'COMPLETED'
                          AND (e.occurred_at AT TIME ZONE 'Africa/Cairo')::date = @date)
              AND NOT EXISTS (SELECT 1 FROM settlement_records r
                              WHERE r.settlement_file_id = @file AND r.payment_reference = p.reference)
            ORDER BY p.reference
            """, connection, transaction))
        {
            missing.Parameters.AddWithValue("biller", billerId);
            missing.Parameters.AddWithValue("date", businessDate);
            missing.Parameters.AddWithValue("file", runId);
            await using var reader = await missing.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                items.Add((reader.GetString(0), DifferenceType.MissingFromFile, reader.GetGuid(1), null, reader.GetDecimal(2), null, "COMPLETED"));
        }

        foreach (var item in items)
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO reconciliation_items (id, settlement_file_id, payment_id, payment_reference, difference_type,
                    file_amount, paylink_amount, file_status, paylink_status)
                VALUES (gen_random_uuid(), @file, @payment, @reference, @type, @fileAmount, @amount, @fileStatus, @status)
                """, connection, transaction);
            insert.Parameters.AddWithValue("file", runId);
            Add(insert, "payment", NpgsqlDbType.Uuid, item.PaymentId);
            insert.Parameters.AddWithValue("reference", item.Reference);
            insert.Parameters.AddWithValue("type", item.Type);
            Add(insert, "fileAmount", NpgsqlDbType.Numeric, item.FileAmount);
            Add(insert, "amount", NpgsqlDbType.Numeric, item.Amount);
            Add(insert, "fileStatus", NpgsqlDbType.Varchar, item.FileStatus);
            Add(insert, "status", NpgsqlDbType.Varchar, item.Status);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await using (var done = new NpgsqlCommand("""
            UPDATE settlement_files SET status = 'COMPLETED', matched_count = @matched, completed_at = now(), last_error = NULL
            WHERE id = @id
            """, connection, transaction))
        {
            done.Parameters.AddWithValue("matched", matched);
            done.Parameters.AddWithValue("id", runId);
            await done.ExecuteNonQueryAsync(ct);
        }

        await AuditWriter.WriteAsync(connection, transaction, Consumer, "RECONCILIATION_COMPLETED",
            "SettlementFile", runId, $"{items.Count} differences", ct);
        await transaction.CommitAsync(ct);
    }

    public async Task MarkFailedAsync(Guid runId, string error, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(
            "UPDATE settlement_files SET status = 'FAILED', last_error = @error WHERE id = @id AND status = 'PENDING'");
        command.Parameters.AddWithValue("error", error.Length > 500 ? error[..500] : error);
        command.Parameters.AddWithValue("id", runId);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<Guid>> PendingRunsAsync(CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT id FROM settlement_files WHERE status = 'PENDING' ORDER BY created_at LIMIT 100");
        await using var reader = await command.ExecuteReaderAsync(ct);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(ct)) ids.Add(reader.GetGuid(0));
        return ids;
    }

    public async Task<ReconciliationReport?> GetReportAsync(Guid runId, CancellationToken ct)
    {
        // Items are read after the header. They commit with the COMPLETED status, so a completed header has them all.
        ReconciliationReport report;
        await using (var command = dataSource.CreateCommand("""
            SELECT f.id, b.code, f.business_date, f.status, f.created_at, f.completed_at, f.record_count, f.matched_count, f.last_error
            FROM settlement_files f JOIN billers b ON b.id = f.biller_id WHERE f.id = @id
            """))
        {
            command.Parameters.AddWithValue("id", runId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            report = new ReconciliationReport(reader.GetGuid(0), reader.GetString(1), reader.GetFieldValue<DateOnly>(2),
                reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4),
                reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5), reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7), reader.IsDBNull(8) ? null : reader.GetString(8), []);
        }

        await using var items = dataSource.CreateCommand("""
            SELECT payment_reference, difference_type, payment_id, file_amount, paylink_amount, file_status, paylink_status, review_status
            FROM reconciliation_items WHERE settlement_file_id = @id ORDER BY payment_reference, difference_type
            """);
        items.Parameters.AddWithValue("id", runId);
        await using var rows = await items.ExecuteReaderAsync(ct);
        var list = new List<DiscrepancyResponse>();
        while (await rows.ReadAsync(ct))
            list.Add(new DiscrepancyResponse(rows.GetString(0), rows.GetString(1),
                rows.IsDBNull(2) ? null : rows.GetGuid(2),
                rows.IsDBNull(3) ? null : rows.GetDecimal(3),
                rows.IsDBNull(4) ? null : rows.GetDecimal(4),
                rows.IsDBNull(5) ? null : rows.GetString(5),
                rows.IsDBNull(6) ? null : rows.GetString(6),
                rows.GetString(7)));
        return report with { Discrepancies = list };
    }

    private static void Add(NpgsqlCommand command, string name, NpgsqlDbType type, object? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, type) { Value = value ?? DBNull.Value });
}
