using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using PayLink.Api.Billers;
using PayLink.Api.Fees;
using PayLink.Api.Fraud;
using PayLink.Api.Wallets;

namespace PayLink.Api.Payments;

public sealed class PaymentService(
    NpgsqlDataSource dataSource,
    WalletLedger ledger,
    IOptionsSnapshot<FeeOptions> fees,
    IOptionsSnapshot<LimitOptions> limits,
    TimeProvider time)
{
    /// <summary>
    /// Creates the payment and holds the money in one transaction. Locking the customer's wallet first
    /// serialises that customer's requests, which covers duplicates (hard case 1) and races (hard case 4).
    /// </summary>
    public async Task<PayResult> PayAsync(PayRequest request, string? idempotencyKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128)
            throw new ArgumentException("An Idempotency-Key header of at most 128 characters is required.");
        if (request.Amount <= 0 || request.Amount > 1_000_000_000m || decimal.Round(request.Amount, 2) != request.Amount)
            throw new ArgumentException("Amount must be positive with no more than two decimal places.");

        var inputs = request.Inputs ?? [];
        var hash = Hash(request, inputs);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var account = await CustomerAccounts.LockAsync(connection, transaction, request.CustomerId, cancellationToken)
            ?? throw new KeyNotFoundException("Customer was not found.");

        if (await FindByKeyAsync(connection, transaction, request.CustomerId, idempotencyKey, cancellationToken) is { } original)
        {
            if (original.Hash != hash) throw new IdempotencyConflictException();
            return new PayResult(original.Payment, Replayed: true);
        }

        var service = await BillerCatalog.FindActiveAsync(connection, transaction, request.ServiceId, cancellationToken)
            ?? throw new ArgumentException("The service does not exist or is disabled.");
        var missing = service.RequiredFields.Where(f => !inputs.TryGetValue(f, out var v) || string.IsNullOrWhiteSpace(v)).ToList();
        if (missing.Count > 0) throw new ArgumentException($"Missing required fields: {string.Join(", ", missing)}.");
        if (request.AgentId is { } agentId && !await IsAgentAsync(connection, transaction, agentId, cancellationToken))
            throw new ArgumentException("AgentId does not belong to an agent.");

        var now = time.GetUtcNow();
        var fee = new FeeCalculator(fees.Value).Fee(service.BillerCode, service.Category, request.Amount, CairoCalendar.Day(now));
        var total = request.Amount + fee;
        var rules = limits.Value;
        var (recent, paidToday) = await HistoryAsync(connection, transaction, request.CustomerId,
            now.AddSeconds(-rules.VelocityWindowSeconds), CairoCalendar.StartOfDayUtc(now), cancellationToken);
        var fraud = FraudChain.Build(rules).Check(new FraudContext(request.Amount, service.MinAmount, service.MaxAmount,
            account.Verified, account.BlockedUntil, account.VelocityBlockedUntil, recent, paidToday, now));

        var id = Guid.NewGuid();
        var reference = $"PL-{id:N}";
        await InsertAsync(connection, transaction, id, reference, request, inputs, fee, total, hash, idempotencyKey, now, cancellationToken);

        if (fraud.BlockUntil is { } until)
            await CustomerAccounts.BlockForVelocityAsync(connection, transaction, request.CustomerId, until, cancellationToken);

        var reason = fraud.Reason;
        if (fraud.Allowed && !await ledger.TryHoldAsync(connection, transaction, account.WalletId, id, total,
                request.CustomerId.ToString(), cancellationToken))
            reason = "insufficient funds";

        var status = PaymentState.For(PaymentStatus.Initiated)
            .On(reason is null ? PaymentEvent.ChecksPassed : PaymentEvent.ChecksFailed);
        await SaveTransitionAsync(connection, transaction, id, PaymentStatus.Initiated, status, reason,
            reason ?? "checks passed, funds held", now, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return new PayResult(new PaymentResponse(id, reference, status.ToCode(), request.Amount, fee, total, reason), Replayed: false);
    }

    public async Task<PaymentResponse?> GetAsync(Guid paymentId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT id, reference, status, amount, fee_amount, total_amount, failure_reason
            FROM payments WHERE id = @id;
            """, connection);
        command.Parameters.AddWithValue("id", paymentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    private static PaymentResponse Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetDecimal(3),
        reader.GetDecimal(4), reader.GetDecimal(5), reader.IsDBNull(6) ? null : reader.GetString(6));

    private static string Hash(PayRequest request, Dictionary<string, string> inputs)
    {
        // Canonical form: 350 and 350.00, or reordered inputs, are the same request.
        var canonical = JsonSerializer.Serialize(new
        {
            request.ServiceId,
            request.AgentId,
            Amount = request.Amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            Inputs = inputs.OrderBy(i => i.Key, StringComparer.Ordinal).Select(i => new[] { i.Key, i.Value }),
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static async Task<(string Hash, PaymentResponse Payment)?> FindByKeyAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, Guid requesterId, string key, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT p.id, p.reference, p.status, p.amount, p.fee_amount, p.total_amount, p.failure_reason, i.request_hash
            FROM idempotency_records i JOIN payments p ON p.id = i.payment_id
            WHERE i.requester_id = @requester AND i.idempotency_key = @key;
            """, connection, transaction);
        command.Parameters.AddWithValue("requester", requesterId);
        command.Parameters.AddWithValue("key", key);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? (reader.GetString(7), Read(reader)) : null;
    }

    private static async Task<bool> IsAgentAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid agentId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM users WHERE id = @id AND role = 'AGENT');", connection, transaction);
        command.Parameters.AddWithValue("id", agentId);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<(int Recent, decimal PaidToday)> HistoryAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, Guid customerId, DateTimeOffset windowStart, DateTimeOffset dayStart,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT COUNT(*) FILTER (WHERE created_at > @window),
                   COALESCE(SUM(amount) FILTER (WHERE created_at >= @day
                       AND status IN ('FUNDS_HELD','SENT_TO_BILLER','UNKNOWN','COMPLETED')), 0)
            FROM payments WHERE customer_id = @customer;
            """, connection, transaction);
        command.Parameters.AddWithValue("window", windowStart.ToUniversalTime());
        command.Parameters.AddWithValue("day", dayStart);
        command.Parameters.AddWithValue("customer", customerId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return ((int)reader.GetInt64(0), reader.GetDecimal(1));
    }

    private static async Task InsertAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid id,
        string reference, PayRequest request, Dictionary<string, string> inputs, decimal fee, decimal total,
        string hash, string key, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO payments (id, reference, customer_id, agent_id, service_id, inputs, amount, fee_amount,
                                  total_amount, status, created_at, updated_at)
            VALUES (@id, @reference, @customer, @agent, @service, @inputs, @amount, @fee, @total, 'INITIATED', @now, @now);
            INSERT INTO idempotency_records (requester_id, idempotency_key, request_hash, payment_id)
            VALUES (@customer, @key, @hash, @id);
            """, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("reference", reference);
        command.Parameters.AddWithValue("customer", request.CustomerId);
        command.Parameters.AddWithValue("agent", NpgsqlDbType.Uuid, (object?)request.AgentId ?? DBNull.Value);
        command.Parameters.AddWithValue("service", request.ServiceId);
        command.Parameters.AddWithValue("inputs", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(inputs));
        command.Parameters.AddWithValue("amount", request.Amount);
        command.Parameters.AddWithValue("fee", fee);
        command.Parameters.AddWithValue("total", total);
        command.Parameters.AddWithValue("now", now.ToUniversalTime());
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("hash", hash);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task SaveTransitionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid paymentId, PaymentStatus from, PaymentStatus to, string? failureReason, string cause,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE payments SET status = @to, failure_reason = @reason, updated_at = @now WHERE id = @id;
            INSERT INTO payment_transitions (payment_id, from_status, to_status, cause, occurred_at)
            VALUES (@id, @from, @to, @cause, @now);
            """, connection, transaction);
        command.Parameters.AddWithValue("id", paymentId);
        command.Parameters.AddWithValue("from", from.ToCode());
        command.Parameters.AddWithValue("to", to.ToCode());
        command.Parameters.AddWithValue("reason", NpgsqlDbType.Varchar, (object?)failureReason ?? DBNull.Value);
        command.Parameters.AddWithValue("cause", cause);
        command.Parameters.AddWithValue("now", now.ToUniversalTime());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
