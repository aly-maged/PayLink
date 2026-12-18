using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using PayLink.Api.Audit;
using PayLink.Api.Billers;
using PayLink.Api.Catalog;
using PayLink.Api.Fees;
using PayLink.Api.Fraud;
using PayLink.Api.Messaging;
using PayLink.Api.Notifications;
using PayLink.Api.Wallets;

namespace PayLink.Api.Payments;

/// <summary>
/// Orchestrates brief section 2.2 in three steps:
/// 1) one transaction: idempotency, fraud rules, hold, mark as sent;
/// 2) call the biller with no transaction or lock open;
/// 3) one transaction: apply the biller's result.
/// </summary>
public sealed class PaymentService(NpgsqlDataSource dataSource, CatalogService catalog, BillerAdapterFactory billers,
    IConfiguration configuration, ILogger<PaymentService> logger)
{
    private const string Select = """
        SELECT p.id, p.reference, p.customer_id, p.amount, p.fee_amount, p.total_amount, p.status, p.failure_reason, p.agent_id, c.amount
        FROM payments p
        LEFT JOIN commissions c ON c.payment_id = p.id
        """;

    private static readonly TimeZoneInfo Cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");

    public async Task<InquiryResponse> InquireAsync(InquiryRequest request, CancellationToken ct)
    {
        var (service, biller, adapter, inputs) = await ResolveAsync(request.ServiceId, request.Inputs, ct);
        var amount = adapter.SupportsInquiry
            ? await adapter.InquireAsync(inputs, ct) ?? throw new PaymentRequestException(502, $"{biller.Name} could not return the bill. Try again later.")
            : request.Amount ?? throw new PaymentRequestException(400, "Amount is required for this service.");
        CheckMoney(amount);

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var fee = await FeeRepository.GetFeeAsync(connection, service.Id, biller.Id, amount, Today(DateTimeOffset.UtcNow), ct);
        return new InquiryResponse(service.Id, amount, fee, amount + fee);
    }

    public Task<(PaymentResponse Payment, bool Created)> PayAsync(Guid customerId, string? key, PayRequest request, CancellationToken ct) =>
        PayInternalAsync(customerId, customerId, null, key, request.ServiceId, request.Inputs, request.Amount, ct);

    public Task<(PaymentResponse Payment, bool Created)> PayAsAgentAsync(Guid agentId, string? key, AgentPayRequest request, CancellationToken ct)
    {
        if (request.CustomerId == Guid.Empty)
            throw new PaymentRequestException(400, "CustomerId is required.");
        return PayInternalAsync(agentId, request.CustomerId, agentId, key, request.ServiceId, request.Inputs, request.Amount, ct);
    }

    private async Task<(PaymentResponse Payment, bool Created)> PayInternalAsync(
        Guid requesterId, Guid customerId, Guid? agentId, string? key, Guid serviceId, Dictionary<string, string>? rawInputs, decimal amount, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 120)
            throw new PaymentRequestException(400, "An Idempotency-Key header of at most 120 characters is required.");
        CheckMoney(amount);
        var hash = Hash(customerId, serviceId, amount, rawInputs);

        // A replay returns the original result even if the biller has been disabled since.
        if (await FindByKeyAsync(requesterId, key, hash, ct) is { } replay) return (replay, false);

        var (service, biller, adapter, inputs) = await ResolveAsync(serviceId, rawInputs, ct);

        // D-16: for a biller with a live inquiry (ElectroCo, AquaCo) the payment must equal the bill the biller reports now.
        // Checked before any row, hold or ledger entry exists, so a mismatch or a failed inquiry moves no money.
        // A replay was answered above and never reaches this point, so it does not depend on the biller being reachable.
        if (adapter.SupportsInquiry)
        {
            var due = await adapter.InquireAsync(inputs, ct)
                ?? throw new PaymentRequestException(502, $"{biller.Name} could not confirm the bill, so nothing was charged. Try again later.");
            if (due != amount)
                throw new PaymentRequestException(422,
                    string.Create(CultureInfo.InvariantCulture, $"The amount must equal the bill from {biller.Name}: {due:0.00} EGP. Nothing was charged."));
        }

        var id = Guid.NewGuid();
        var reference = "PL-" + id.ToString("N").ToUpperInvariant();
        var who = requesterId.ToString();

        bool raced = false, rejected = false;
        await using (var connection = await dataSource.OpenConnectionAsync(ct))
        {
            var fee = await FeeRepository.GetFeeAsync(connection, service.Id, biller.Id, amount, Today(DateTimeOffset.UtcNow), ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);

            if (agentId is { } agent)
            {
                await using var checkCustomer = new NpgsqlCommand(
                    "SELECT status FROM users WHERE id = @id AND role = 'CUSTOMER'", connection, transaction);
                checkCustomer.Parameters.AddWithValue("id", customerId);
                var customerStatus = await checkCustomer.ExecuteScalarAsync(ct) as string
                    ?? throw new PaymentRequestException(404, "Customer was not found.");
                if (customerStatus != "ACTIVE")
                    throw new PaymentRequestException(422, "This customer account is disabled.");

                await using var checkAgent = new NpgsqlCommand(
                    "SELECT EXISTS (SELECT 1 FROM wallets WHERE user_id = @agent)", connection, transaction);
                checkAgent.Parameters.AddWithValue("agent", agent);
                if (!(bool)(await checkAgent.ExecuteScalarAsync(ct) ?? false))
                    throw new PaymentRequestException(422, "Agent wallet was not found.");
            }

            var wallet = await WalletLedger.LockWalletAsync(connection, transaction, customerId, ct)
                ?? throw new PaymentRequestException(404, "Wallet was not found.");

            // Check again now that concurrent requests of this account are serialized.
            // Same connection on purpose: asking the pool for a second one while holding the lock can starve it.
            await using (var used = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM idempotency_records WHERE requester_id = @requester AND idempotency_key = @key)", connection, transaction))
            {
                used.Parameters.AddWithValue("requester", requesterId);
                used.Parameters.AddWithValue("key", key);
                raced = (bool)(await used.ExecuteScalarAsync(ct))!;
            }
            if (!raced)
            {
                var now = DateTimeOffset.UtcNow;
                var context = await FraudDataReader.LoadAsync(connection, transaction, customerId, amount,
                    service.MinAmount, service.MaxAmount, now, DayStart(now), configuration.GetValue("Fraud:VelocityWindowSeconds", 60), ct);
                var rejection = FraudChain.Create(configuration.GetValue("Fraud:VelocityMaxPayments", 5), configuration.GetValue("Fraud:VelocityBlockMinutes", 10))
                    .Check(context);
                var total = amount + fee;
                if (rejection is null && await WalletLedger.AvailableAsync(connection, transaction, wallet, ct) < total)
                    rejection = new FraudResult("Insufficient funds.");

                await ExecuteAsync(connection, transaction, """
                    INSERT INTO payments (id, reference, customer_id, agent_id, service_id, customer_inputs, amount, fee_amount, total_amount, created_at)
                    VALUES (@id, @reference, @customer, @agent, @service, @inputs::jsonb, @amount, @fee, @total, clock_timestamp())
                    """, ct, ("id", id), ("reference", reference), ("customer", customerId), ("agent", (object?)agentId ?? DBNull.Value),
                    ("service", service.Id), ("inputs", JsonSerializer.Serialize(inputs)), ("amount", amount), ("fee", fee), ("total", total));

                await using var idem = new NpgsqlCommand("""
                    INSERT INTO idempotency_records (id, requester_id, idempotency_key, request_hash, payment_id)
                    VALUES (gen_random_uuid(), @requester, @key, @hash, @id)
                    ON CONFLICT (requester_id, idempotency_key) DO NOTHING
                    """, connection, transaction);
                idem.Parameters.AddWithValue("requester", requesterId);
                idem.Parameters.AddWithValue("key", key);
                idem.Parameters.AddWithValue("hash", hash);
                idem.Parameters.AddWithValue("id", id);
                if (await idem.ExecuteNonQueryAsync(ct) == 0)
                {
                    await transaction.RollbackAsync(ct);
                    raced = true;
                }
                else
                {
                    await EventAsync(connection, transaction, id, "CREATED", null, PaymentStatus.Initiated, null, ct);

                    var payment = new Payment(id);
                    if (rejection is not null)
                    {
                        await MoveAsync(connection, transaction, payment, PaymentTrigger.RejectedByFraudOrFunds, rejection.Reason, ct);
                        if (rejection.BlockUntil is { } until)
                        {
                            await WalletLedger.SetBlockedUntilAsync(connection, transaction, customerId, until, ct);
                            await AuditWriter.WriteAsync(connection, transaction, "FRAUD_CHECKS", "ACCOUNT_BLOCKED", "User", customerId, rejection.Reason, ct);
                        }
                    }
                    else
                    {
                        await WalletLedger.HoldAsync(connection, transaction, wallet, id, total, who, ct);
                        await MoveAsync(connection, transaction, payment, PaymentTrigger.FundsHeld, null, ct);
                        // Recorded before the call: after a crash the payment counts as sent, never as safe to refund.
                        await MoveAsync(connection, transaction, payment, PaymentTrigger.SentToBiller, null, ct);
                    }

                    await transaction.CommitAsync(ct);
                    rejected = rejection is not null;
                }
            }
        }

        if (raced) return ((await FindByKeyAsync(requesterId, key, hash, ct))!, false);
        if (rejected) return ((await GetAsync(id, ct))!, true);

        // From here on a disconnecting client must not interrupt the money flow.
        var result = await adapter.PayAsync(new BillerPayment(reference, inputs, amount), CancellationToken.None);
        await ApplyResultAsync(id, result, adapter.Key, CancellationToken.None);
        return ((await GetAsync(id, CancellationToken.None))!, true);
    }

    /// <summary>Applies a biller result (direct answer or callback). Late or duplicate results are logged and ignored.</summary>
    public async Task ApplyResultAsync(Guid paymentId, BillerResult result, string source, CancellationToken ct)
    {
        if (result.Outcome == BillerOutcome.Pending) return;

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        PaymentStatus status;
        decimal total, fee;
        Guid wallet;
        Guid? agentId;
        await using (var command = new NpgsqlCommand("""
            SELECT p.status, p.total_amount, p.fee_amount, w.id, p.agent_id
            FROM payments p JOIN wallets w ON w.user_id = p.customer_id
            WHERE p.id = @id FOR UPDATE OF p
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("id", paymentId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                logger.LogWarning("Ignored {Outcome} from {Source}: payment {Payment} does not exist", result.Outcome, source, paymentId);
                return;
            }
            (status, total, fee, wallet, agentId) = (
                PaymentStatusNames.FromDb(reader.GetString(0)),
                reader.GetDecimal(1),
                reader.GetDecimal(2),
                reader.GetGuid(3),
                reader.IsDBNull(4) ? (Guid?)null : reader.GetGuid(4));
        }

        var unknown = status == PaymentStatus.Unknown;
        var trigger = result.Outcome switch
        {
            BillerOutcome.Confirmed => unknown ? PaymentTrigger.BillerLaterConfirmed : PaymentTrigger.BillerConfirmed,
            BillerOutcome.Refused => unknown ? PaymentTrigger.BillerLaterRefused : PaymentTrigger.BillerRefused,
            _ => PaymentTrigger.BillerTimedOut,
        };

        var payment = Payment.Rehydrate(paymentId, status);
        try
        {
            await MoveAsync(connection, transaction, payment, trigger, result.Message, ct);
        }
        catch (InvalidTransitionException e)
        {
            logger.LogWarning("Ignored {Outcome} from {Source} for payment {Payment}: {Reason}", result.Outcome, source, paymentId, e.Message);
            await EventAsync(connection, transaction, paymentId, "IGNORED", status, null, $"{source}: {result.Outcome}", ct);
            await transaction.CommitAsync(ct);
            return;
        }

        if (payment.Status == PaymentStatus.Completed)
        {
            await WalletLedger.CaptureAsync(connection, transaction, wallet, paymentId, total, fee, source, ct);
            if (agentId is { } agent)
            {
                var rate = configuration.GetValue("Fees:AgentCommissionRate", FeeCalculator.DefaultAgentCommissionRate);
                var commission = FeeCalculator.CalculateCommission(fee, rate);
                await using var insertCommission = new NpgsqlCommand("""
                    INSERT INTO commissions (id, payment_id, agent_id, rate, amount)
                    VALUES (gen_random_uuid(), @payment, @agent, @rate, @amount)
                    ON CONFLICT (payment_id) DO NOTHING
                    """, connection, transaction);
                insertCommission.Parameters.AddWithValue("payment", paymentId);
                insertCommission.Parameters.AddWithValue("agent", agent);
                insertCommission.Parameters.AddWithValue("rate", rate);
                insertCommission.Parameters.AddWithValue("amount", commission);
                if (await insertCommission.ExecuteNonQueryAsync(ct) == 1 && commission > 0m)
                    await WalletLedger.CreditCommissionAsync(connection, transaction, agent, paymentId, commission, source, ct);
            }
            await NotificationOutbox.EnqueueAsync(connection, transaction, paymentId, NotificationOutbox.Completed,
                MessagingSettings.Enabled(configuration), ct);
        }
        else if (payment.Status == PaymentStatus.Failed)
        {
            await WalletLedger.ReleaseAsync(connection, transaction, wallet, paymentId, total, source, ct);
            await ExecuteAsync(connection, transaction, """
                INSERT INTO refunds (id, payment_id, type, status, amount, decided_at)
                VALUES (gen_random_uuid(), @id, 'FAILED_RELEASE', 'APPROVED', @amount, now())
                """, ct, ("id", paymentId), ("amount", total));
            await MoveAsync(connection, transaction, payment, PaymentTrigger.HoldReleased, result.Message, ct);
            await NotificationOutbox.EnqueueAsync(connection, transaction, paymentId, NotificationOutbox.Failed,
                MessagingSettings.Enabled(configuration), ct);
        }
        else if (payment.Status == PaymentStatus.Unknown)
        {
            // Re-query times are counted from this moment (FR-13); PaymentRecovery runs them.
            await ExecuteAsync(connection, transaction, "UPDATE payments SET next_retry_at = now() + make_interval(secs => @delay) WHERE id = @id", ct,
                ("id", paymentId), ("delay", (double)RetrySchedule.Seconds(configuration)[0]));
        }

        await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<AgentPaymentSummaryResponse>> ListAgentPaymentsAsync(Guid agentId, int limit, CancellationToken ct)
    {
        limit = Math.Clamp(limit, 1, 100);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT p.id, p.reference, p.customer_id, u.full_name, b.name || ' · ' || s.name,
                   p.amount, p.fee_amount, p.total_amount, c.amount, p.status, p.failure_reason, p.created_at
            FROM payments p
            JOIN users u ON u.id = p.customer_id
            JOIN biller_services s ON s.id = p.service_id
            JOIN billers b ON b.id = s.biller_id
            LEFT JOIN commissions c ON c.payment_id = p.id
            WHERE p.agent_id = @agent
            ORDER BY p.created_at DESC
            LIMIT @limit
            """, connection);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("limit", limit);
        await using var r = await command.ExecuteReaderAsync(ct);
        var list = new List<AgentPaymentSummaryResponse>();
        while (await r.ReadAsync(ct))
            list.Add(new AgentPaymentSummaryResponse(
                r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetString(3), r.GetString(4),
                r.GetDecimal(5), r.GetDecimal(6), r.GetDecimal(7),
                r.IsDBNull(8) ? null : r.GetDecimal(8),
                r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10),
                r.GetFieldValue<DateTimeOffset>(11)));
        return list;
    }

    public Task<PaymentResponse?> GetAsync(Guid id, CancellationToken ct) => ReadOneAsync($"{Select} WHERE p.id = @value", id, ct);

    /// <summary>For biller callbacks: only a payment of that biller can be addressed.</summary>
    public Task<PaymentResponse?> FindByReferenceAsync(string reference, string adapterKey, CancellationToken ct) => ReadOneAsync($"""
        {Select} JOIN biller_services s ON s.id = p.service_id JOIN billers b ON b.id = s.biller_id
        WHERE p.reference = @value AND b.adapter_key = @key
        """, reference, ct, ("key", adapterKey));

    public async Task<PaymentDetailResponse?> GetHistoryAsync(string reference, CancellationToken ct)
    {
        var payment = await ReadOneAsync($"{Select} WHERE p.reference = @value", reference, ct);
        if (payment is null) return null;

        await using var command = dataSource.CreateCommand(
            "SELECT event_type, from_status, to_status, detail, occurred_at FROM payment_events WHERE payment_id = @id ORDER BY occurred_at");
        command.Parameters.AddWithValue("id", payment.Id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var events = new List<PaymentEventResponse>();
        string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        while (await reader.ReadAsync(ct))
            events.Add(new PaymentEventResponse(reader.GetString(0), Text(1), Text(2), Text(3), reader.GetFieldValue<DateTimeOffset>(4)));
        await reader.CloseAsync();

        await using var messages = dataSource.CreateCommand(
            "SELECT channel, template_code, status, attempt_count FROM notifications WHERE payment_id = @id ORDER BY channel");
        messages.Parameters.AddWithValue("id", payment.Id);
        await using var rows = await messages.ExecuteReaderAsync(ct);
        var notifications = new List<NotificationResponse>();
        while (await rows.ReadAsync(ct))
            notifications.Add(new NotificationResponse(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetInt16(3)));
        return new PaymentDetailResponse(payment, events, notifications);
    }

    private async Task<PaymentResponse?> FindByKeyAsync(Guid customerId, string key, string hash, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT request_hash, payment_id FROM idempotency_records WHERE requester_id = @customer AND idempotency_key = @key");
        command.Parameters.AddWithValue("customer", customerId);
        command.Parameters.AddWithValue("key", key);
        Guid paymentId;
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return null;
            if (reader.GetString(0) != hash)
                throw new PaymentRequestException(409, "This Idempotency-Key was already used for a different request.");
            paymentId = reader.GetGuid(1);
        }
        return await GetAsync(paymentId, ct);
    }

    private async Task<(ServiceResponse, BillerResponse, IBillerAdapter, Dictionary<string, string>)> ResolveAsync(
        Guid serviceId, Dictionary<string, string>? inputs, CancellationToken ct)
    {
        var all = await catalog.ListBillersAsync(includeDisabled: true, ct);
        var biller = all.FirstOrDefault(b => b.Services.Any(s => s.Id == serviceId))
            ?? throw new PaymentRequestException(404, "Service was not found.");
        var service = biller.Services.First(s => s.Id == serviceId);
        if (biller.Status != "ACTIVE" || service.Status != "ACTIVE")
            throw new PaymentRequestException(422, "This service is not available.");
        var adapter = billers.Find(biller.AdapterKey)
            ?? throw new PaymentRequestException(422, "This biller is not integrated yet.");

        var accepted = new Dictionary<string, string>();
        foreach (var field in service.InputFields)
        {
            var value = inputs?.GetValueOrDefault(field.Name)?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                if (field.Required) throw new PaymentRequestException(400, $"Input '{field.Name}' is required.");
                continue;
            }
            if (value.Length > 100 || (field.Pattern is not null && !Regex.IsMatch(value, field.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100))))
                throw new PaymentRequestException(400, $"Input '{field.Name}' is not valid.");
            accepted[field.Name] = value;
        }
        return (service, biller, adapter, accepted);
    }

    private static async Task MoveAsync(NpgsqlConnection c, NpgsqlTransaction t, Payment payment, PaymentTrigger trigger, string? detail, CancellationToken ct)
    {
        var move = payment.Apply(trigger, DateTimeOffset.UtcNow, detail);
        var failed = move.To is PaymentStatus.Rejected or PaymentStatus.Failed;
        await ExecuteAsync(c, t, """
            UPDATE payments SET status = @status, updated_at = now(), failure_reason = COALESCE(@reason, failure_reason) WHERE id = @id
            """, ct, ("id", payment.Id), ("status", move.To.ToDb()), ("reason", failed && detail is not null ? detail : DBNull.Value));
        await EventAsync(c, t, payment.Id, trigger.ToString(), move.From, move.To, detail, ct);
    }

    private static Task EventAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid paymentId, string type,
        PaymentStatus? from, PaymentStatus? to, string? detail, CancellationToken ct) => ExecuteAsync(c, t, """
            INSERT INTO payment_events (id, payment_id, event_type, from_status, to_status, detail, occurred_at)
            VALUES (gen_random_uuid(), @payment, @type, @from, @to, @detail, clock_timestamp())
            """, ct, ("payment", paymentId), ("type", type), ("from", (object?)from?.ToDb() ?? DBNull.Value),
            ("to", (object?)to?.ToDb() ?? DBNull.Value), ("detail", (object?)detail ?? DBNull.Value));

    private static async Task ExecuteAsync(NpgsqlConnection c, NpgsqlTransaction t, string sql, CancellationToken ct, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, c, t);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync(ct);
    }

    private async Task<PaymentResponse?> ReadOneAsync(string sql, object value, CancellationToken ct, params (string Name, object Value)[] more)
    {
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("value", value);
        foreach (var (name, extra) in more) command.Parameters.AddWithValue(name, extra);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        var status = reader.GetString(6);
        var reason = reader.IsDBNull(7) ? null : reader.GetString(7);
        var message = status switch
        {
            "COMPLETED" => "Payment completed.",
            "REJECTED" => reason ?? "Payment rejected.",
            "REFUNDED" => "Payment failed and the money is back in your wallet.",
            _ => "Your payment is being processed. The money stays held until the biller answers.",
        };
        return new PaymentResponse(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetDecimal(3),
            reader.GetDecimal(4), reader.GetDecimal(5), status, reason, message,
            reader.IsDBNull(8) ? null : reader.GetGuid(8),
            reader.IsDBNull(9) ? null : reader.GetDecimal(9));
    }

    private static void CheckMoney(decimal amount)
    {
        if (amount <= 0 || amount > 1_000_000_000m || decimal.Round(amount, 2) != amount)
            throw new PaymentRequestException(400, "Amount must be positive with at most two decimal places.");
    }

    private static string Hash(Guid customerId, Guid serviceId, decimal amount, Dictionary<string, string>? rawInputs)
    {
        var inputs = new SortedDictionary<string, string>(rawInputs ?? [], StringComparer.Ordinal);
        var text = $"{customerId}|{serviceId}|{amount.ToString("0.00", CultureInfo.InvariantCulture)}|{JsonSerializer.Serialize(inputs)}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Cairo).DateTime);

    private static DateTimeOffset DayStart(DateTimeOffset now)
    {
        var midnight = TimeZoneInfo.ConvertTime(now, Cairo).Date;
        return new DateTimeOffset(midnight, Cairo.GetUtcOffset(midnight));
    }
}
