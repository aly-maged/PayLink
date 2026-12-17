using Npgsql;
using PayLink.Api.Billers;

namespace PayLink.Api.Payments;

/// <summary>
/// Crash recovery and the FR-13 re-queries. Nothing here refunds on silence: money moves only on a
/// definite answer from the biller.
/// </summary>
public sealed class PaymentRecovery(NpgsqlDataSource dataSource, PaymentService payments, BillerAdapterFactory billers,
    IConfiguration configuration, ILogger<PaymentRecovery> logger)
{
    /// <summary>
    /// Payments left in SENT_TO_BILLER (crash, or a callback that never came) become UNKNOWN.
    /// The threshold must be well above the biller timeout, so calls still in flight are left alone.
    /// </summary>
    public async Task RecoverStuckAsync(CancellationToken ct)
    {
        var ids = new List<Guid>();
        await using (var command = dataSource.CreateCommand("""
            SELECT id FROM payments
            WHERE status = 'SENT_TO_BILLER' AND updated_at <= now() - make_interval(secs => @age)
            ORDER BY updated_at LIMIT 100
            """))
        {
            command.Parameters.AddWithValue("age", (double)configuration.GetValue("Recovery:StuckAfterSeconds", 120));
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) ids.Add(reader.GetGuid(0));
        }

        foreach (var id in ids)
            await payments.ApplyResultAsync(id, new BillerResult(BillerOutcome.NoAnswer, "No result recorded in time."), "crash-recovery", ct);
    }

    /// <summary>Re-queries UNKNOWN payments that are due: 1, 5 and 15 minutes after they became UNKNOWN.</summary>
    public async Task RequeryDueAsync(CancellationToken ct)
    {
        for (var done = 0; done < 100; done++)
        {
            if (await ClaimAsync(ct) is not var (id, reference, adapterKey)) return;
            try
            {
                if (billers.Find(adapterKey) is not { } adapter) continue;
                var result = await adapter.QueryAsync(reference, ct);
                if (result.Outcome is BillerOutcome.Confirmed or BillerOutcome.Refused)
                    await payments.ApplyResultAsync(id, result, "requery", ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // One broken payment must not stop the others. It stays UNKNOWN with the money held.
                logger.LogError(e, "Re-query failed for {Reference}", reference);
            }
        }
    }

    /// <summary>Counts the re-query and schedules the next one before the biller is called.</summary>
    private async Task<(Guid, string, string)?> ClaimAsync(CancellationToken ct)
    {
        var at = RetrySchedule.Seconds(configuration);
        await using var command = dataSource.CreateCommand("""
            WITH due AS (
                SELECT id, retry_count,
                    CASE retry_count WHEN 0 THEN @gap1 WHEN 1 THEN @gap2 END AS gap
                FROM payments
                WHERE status = 'UNKNOWN' AND retry_count < 3 AND next_retry_at <= now()
                ORDER BY next_retry_at LIMIT 1 FOR UPDATE SKIP LOCKED),
            claimed AS (
                UPDATE payments p SET retry_count = p.retry_count + 1,
                    -- After downtime, keep the spacing instead of firing all re-queries at once.
                    next_retry_at = CASE
                        WHEN due.gap IS NULL THEN NULL
                        WHEN p.next_retry_at + make_interval(secs => due.gap) > now() THEN p.next_retry_at + make_interval(secs => due.gap)
                        ELSE now() + make_interval(secs => due.gap) END
                FROM due WHERE p.id = due.id
                RETURNING p.id, p.reference, p.service_id, p.retry_count),
            logged AS (
                INSERT INTO payment_events (id, payment_id, event_type, detail, occurred_at)
                SELECT gen_random_uuid(), id, 'REQUERY', 'attempt ' || retry_count, clock_timestamp() FROM claimed)
            SELECT c.id, c.reference, b.adapter_key
            FROM claimed c JOIN biller_services s ON s.id = c.service_id JOIN billers b ON b.id = s.biller_id
            """);
        command.Parameters.AddWithValue("gap1", (double)(at[1] - at[0]));
        command.Parameters.AddWithValue("gap2", (double)(at[2] - at[1]));
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetGuid(0), reader.GetString(1), reader.GetString(2)) : null;
    }
}

/// <summary>Seconds after becoming UNKNOWN at which each re-query is due.</summary>
public static class RetrySchedule
{
    public static int[] Seconds(IConfiguration configuration)
    {
        var values = configuration.GetSection("Recovery:RetryAfterSeconds").Get<int[]>() ?? [60, 300, 900];
        return values is [> 0, _, _] && values[0] < values[1] && values[1] < values[2]
            ? values
            : throw new InvalidOperationException("Recovery:RetryAfterSeconds needs three increasing positive values.");
    }
}
