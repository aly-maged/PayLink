using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using PayLink.Api.Audit;

namespace PayLink.Api.Fees;

public sealed record LimitSettingResponse(Guid Id, string Kind, string? VerificationLevel, decimal Value, DateTimeOffset UpdatedAt);

public sealed record ServiceFeeRuleResponse(Guid ServiceId, Guid BillerId, string BillerName, string ServiceCode, string ServiceName,
    Guid? FeeRuleId, string? Strategy, decimal? FixedFee, decimal? Percentage, decimal? MinimumFee,
    decimal? TierThreshold, decimal? TierLowFee, decimal? TierHighFee, DateTimeOffset? UpdatedAt);

public sealed record PromotionResponse(Guid Id, Guid BillerId, string BillerCode, string BillerName, DateOnly StartDate, DateOnly EndDate, DateTimeOffset CreatedAt);

public sealed record AdminConfigResponse(IReadOnlyList<LimitSettingResponse> Limits, IReadOnlyList<ServiceFeeRuleResponse> FeeRules, IReadOnlyList<PromotionResponse> Promotions);

public sealed record UpdateLimitRequest(string? Kind, string? VerificationLevel, decimal Value, string? Reason);

public sealed record UpdateFeeRuleRequest(string? Strategy, decimal? FixedFee, decimal? Percentage, decimal? MinimumFee,
    decimal? TierThreshold, decimal? TierLowFee, decimal? TierHighFee, string? Reason);

public sealed record PromotionRequest(Guid BillerId, DateOnly StartDate, DateOnly EndDate, string? Reason);

public sealed class ConfigException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>FR-24: Runtime editing of fee rules, promotions, and transaction limits with full audit trail.</summary>
public sealed class AdminConfigService(NpgsqlDataSource dataSource)
{
    public async Task<AdminConfigResponse> GetAllAsync(CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);

        var limits = new List<LimitSettingResponse>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT id, kind, verification_level, value, updated_at
            FROM limit_settings
            ORDER BY kind, verification_level NULLS FIRST
            """, connection))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
                limits.Add(new LimitSettingResponse(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetDecimal(3), r.GetFieldValue<DateTimeOffset>(4)));
        }

        var feeRules = new List<ServiceFeeRuleResponse>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT s.id, b.id, b.name, s.code, s.name,
                   f.id, f.strategy, f.fixed_fee, f.percentage, f.minimum_fee, f.tier_threshold, f.tier_low_fee, f.tier_high_fee, f.updated_at
            FROM biller_services s
            JOIN billers b ON b.id = s.biller_id
            LEFT JOIN fee_rules f ON f.service_id = s.id
            ORDER BY b.name, s.name
            """, connection))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            decimal? Dec(int i) => r.IsDBNull(i) ? null : r.GetDecimal(i);
            while (await r.ReadAsync(ct))
                feeRules.Add(new ServiceFeeRuleResponse(
                    r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4),
                    r.IsDBNull(5) ? null : r.GetGuid(5), r.IsDBNull(6) ? null : r.GetString(6),
                    Dec(7), Dec(8), Dec(9), Dec(10), Dec(11), Dec(12),
                    r.IsDBNull(13) ? null : r.GetFieldValue<DateTimeOffset>(13)));
        }

        var promotions = new List<PromotionResponse>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT p.id, p.biller_id, b.code, b.name, p.start_date, p.end_date, p.created_at
            FROM fee_promotions p
            JOIN billers b ON b.id = p.biller_id
            ORDER BY p.start_date DESC, p.created_at DESC
            """, connection))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
                promotions.Add(new PromotionResponse(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3),
                    r.GetFieldValue<DateOnly>(4), r.GetFieldValue<DateOnly>(5), r.GetFieldValue<DateTimeOffset>(6)));
        }

        return new AdminConfigResponse(limits, feeRules, promotions);
    }

    public async Task<LimitSettingResponse> UpdateLimitAsync(Guid adminId, UpdateLimitRequest request, CancellationToken ct)
    {
        var kind = request.Kind?.Trim().ToUpperInvariant();
        if (kind is not ("DAILY" or "SINGLE_MIN" or "SINGLE_MAX"))
            throw new ConfigException(400, "Kind must be DAILY, SINGLE_MIN, or SINGLE_MAX.");

        var level = request.VerificationLevel?.Trim().ToUpperInvariant();
        if (kind == "DAILY" && level is not ("BASIC" or "VERIFIED"))
            throw new ConfigException(400, "VerificationLevel must be BASIC or VERIFIED for DAILY limits.");
        if (kind != "DAILY")
        {
            if (!string.IsNullOrWhiteSpace(level))
                throw new ConfigException(400, "VerificationLevel must be omitted for SINGLE_MIN and SINGLE_MAX.");
            level = null;
        }

        ValidateMoney(request.Value, "Limit value", allowZero: false);
        var reason = ValidateReason(request.Reason);

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        // Lock all limit rows to prevent concurrent SINGLE_MIN > SINGLE_MAX updates.
        var rows = new List<LimitSettingResponse>();
        await using (var lockCmd = new NpgsqlCommand("SELECT id, kind, verification_level, value, updated_at FROM limit_settings FOR UPDATE", connection, transaction))
        await using (var r = await lockCmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
                rows.Add(new LimitSettingResponse(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetDecimal(3), r.GetFieldValue<DateTimeOffset>(4)));
        }

        var target = rows.FirstOrDefault(x => x.Kind == kind && x.VerificationLevel == level)
            ?? throw new ConfigException(404, "Limit setting was not found.");

        if (kind == "SINGLE_MIN")
        {
            var singleMax = rows.FirstOrDefault(x => x.Kind == "SINGLE_MAX")?.Value;
            if (singleMax is not null && request.Value > singleMax.Value)
                throw new ConfigException(400, $"SINGLE_MIN cannot exceed SINGLE_MAX ({singleMax.Value:0.00}).");
        }
        else if (kind == "SINGLE_MAX")
        {
            var singleMin = rows.FirstOrDefault(x => x.Kind == "SINGLE_MIN")?.Value;
            if (singleMin is not null && request.Value < singleMin.Value)
                throw new ConfigException(400, $"SINGLE_MAX cannot be less than SINGLE_MIN ({singleMin.Value:0.00}).");
        }

        DateTimeOffset updatedAt;
        await using (var update = new NpgsqlCommand("""
            UPDATE limit_settings SET value = @value, updated_at = now()
            WHERE id = @id
            RETURNING updated_at
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("id", target.Id);
            update.Parameters.AddWithValue("value", request.Value);
            await using var r = await update.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            updatedAt = r.GetFieldValue<DateTimeOffset>(0);
        }

        var why = string.Create(CultureInfo.InvariantCulture, $"{kind}{(level is null ? "" : $"/{level}")}: {target.Value:0.00} -> {request.Value:0.00} ({reason})");
        await AuditWriter.WriteAsync(connection, transaction, adminId.ToString(), "LIMIT_SETTING_UPDATED", "LimitSetting", target.Id, Truncate(why, 240), ct);
        await transaction.CommitAsync(ct);

        return target with { Value = request.Value, UpdatedAt = updatedAt };
    }

    public async Task<ServiceFeeRuleResponse> UpsertFeeRuleAsync(Guid adminId, Guid serviceId, UpdateFeeRuleRequest request, CancellationToken ct)
    {
        var strategy = request.Strategy?.Trim().ToUpperInvariant();
        if (strategy is not ("FIXED" or "PERCENTAGE" or "TIERED"))
            throw new ConfigException(400, "Strategy must be FIXED, PERCENTAGE, or TIERED.");

        var reason = ValidateReason(request.Reason);

        decimal? fixedFee = null, percentage = null, minFee = null, threshold = null, lowFee = null, highFee = null;
        string newSummary;
        switch (strategy)
        {
            case "FIXED":
                if (request.FixedFee is null) throw new ConfigException(400, "FixedFee is required for FIXED strategy.");
                ValidateMoney(request.FixedFee.Value, "FixedFee", allowZero: true);
                fixedFee = request.FixedFee.Value;
                newSummary = string.Create(CultureInfo.InvariantCulture, $"FIXED {fixedFee:0.00}");
                break;
            case "PERCENTAGE":
                if (request.Percentage is null || request.MinimumFee is null)
                    throw new ConfigException(400, "Percentage and MinimumFee are required for PERCENTAGE strategy.");
                if (request.Percentage.Value < 0m || request.Percentage.Value > 1m || decimal.Round(request.Percentage.Value, 4) != request.Percentage.Value)
                    throw new ConfigException(400, "Percentage must be between 0 and 1 with at most 4 decimal places (e.g. 0.0150).");
                ValidateMoney(request.MinimumFee.Value, "MinimumFee", allowZero: true);
                percentage = request.Percentage.Value;
                minFee = request.MinimumFee.Value;
                newSummary = string.Create(CultureInfo.InvariantCulture, $"PERCENTAGE {percentage:0.0000} min {minFee:0.00}");
                break;
            default:
                if (request.TierThreshold is null || request.TierLowFee is null || request.TierHighFee is null)
                    throw new ConfigException(400, "TierThreshold, TierLowFee, and TierHighFee are required for TIERED strategy.");
                ValidateMoney(request.TierThreshold.Value, "TierThreshold", allowZero: false);
                ValidateMoney(request.TierLowFee.Value, "TierLowFee", allowZero: true);
                ValidateMoney(request.TierHighFee.Value, "TierHighFee", allowZero: true);
                threshold = request.TierThreshold.Value;
                lowFee = request.TierLowFee.Value;
                highFee = request.TierHighFee.Value;
                newSummary = string.Create(CultureInfo.InvariantCulture, $"TIERED <= {threshold:0.00}: {lowFee:0.00} else {highFee:0.00}");
                break;
        }

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        Guid billerId; string billerName, serviceCode, serviceName;
        await using (var svc = new NpgsqlCommand("""
            SELECT b.id, b.name, s.code, s.name
            FROM biller_services s JOIN billers b ON b.id = s.biller_id
            WHERE s.id = @id FOR UPDATE OF s
            """, connection, transaction))
        {
            svc.Parameters.AddWithValue("id", serviceId);
            await using var r = await svc.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new ConfigException(404, "Service was not found.");
            (billerId, billerName, serviceCode, serviceName) = (r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3));
        }

        string oldSummary = "none";
        await using (var existing = new NpgsqlCommand("""
            SELECT strategy, fixed_fee, percentage, minimum_fee, tier_threshold, tier_low_fee, tier_high_fee
            FROM fee_rules WHERE service_id = @service FOR UPDATE
            """, connection, transaction))
        {
            existing.Parameters.AddWithValue("service", serviceId);
            await using var r = await existing.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                oldSummary = r.GetString(0) switch
                {
                    "FIXED" => string.Create(CultureInfo.InvariantCulture, $"FIXED {r.GetDecimal(1):0.00}"),
                    "PERCENTAGE" => string.Create(CultureInfo.InvariantCulture, $"PERCENTAGE {r.GetDecimal(2):0.0000} min {r.GetDecimal(3):0.00}"),
                    _ => string.Create(CultureInfo.InvariantCulture, $"TIERED <= {r.GetDecimal(4):0.00}: {r.GetDecimal(5):0.00} else {r.GetDecimal(6):0.00}"),
                };
            }
        }

        Guid feeRuleId;
        DateTimeOffset updatedAt;
        await using (var upsert = new NpgsqlCommand("""
            INSERT INTO fee_rules (id, service_id, strategy, fixed_fee, percentage, minimum_fee, tier_threshold, tier_low_fee, tier_high_fee, updated_at)
            VALUES (gen_random_uuid(), @service, @strategy, @fixed, @pct, @min, @thresh, @low, @high, now())
            ON CONFLICT (service_id) DO UPDATE SET
                strategy = EXCLUDED.strategy,
                fixed_fee = EXCLUDED.fixed_fee,
                percentage = EXCLUDED.percentage,
                minimum_fee = EXCLUDED.minimum_fee,
                tier_threshold = EXCLUDED.tier_threshold,
                tier_low_fee = EXCLUDED.tier_low_fee,
                tier_high_fee = EXCLUDED.tier_high_fee,
                updated_at = now()
            RETURNING id, updated_at
            """, connection, transaction))
        {
            upsert.Parameters.AddWithValue("service", serviceId);
            upsert.Parameters.AddWithValue("strategy", strategy);
            AddDec(upsert, "fixed", fixedFee);
            AddDec(upsert, "pct", percentage);
            AddDec(upsert, "min", minFee);
            AddDec(upsert, "thresh", threshold);
            AddDec(upsert, "low", lowFee);
            AddDec(upsert, "high", highFee);
            await using var r = await upsert.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            feeRuleId = r.GetGuid(0);
            updatedAt = r.GetFieldValue<DateTimeOffset>(1);
        }

        var why = $"{serviceCode}: {oldSummary} -> {newSummary} ({reason})";
        await AuditWriter.WriteAsync(connection, transaction, adminId.ToString(), "FEE_RULE_UPDATED", "FeeRule", feeRuleId, Truncate(why, 240), ct);
        await transaction.CommitAsync(ct);

        return new ServiceFeeRuleResponse(serviceId, billerId, billerName, serviceCode, serviceName,
            feeRuleId, strategy, fixedFee, percentage, minFee, threshold, lowFee, highFee, updatedAt);
    }

    public async Task<PromotionResponse> CreatePromotionAsync(Guid adminId, PromotionRequest request, CancellationToken ct)
    {
        if (request.EndDate < request.StartDate)
            throw new ConfigException(400, "EndDate must be on or after StartDate.");
        var reason = ValidateReason(request.Reason);

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        string billerCode, billerName;
        await using (var biller = new NpgsqlCommand("SELECT code, name FROM billers WHERE id = @id", connection, transaction))
        {
            biller.Parameters.AddWithValue("id", request.BillerId);
            await using var r = await biller.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new ConfigException(404, "Biller was not found.");
            (billerCode, billerName) = (r.GetString(0), r.GetString(1));
        }

        await EnsureNoOverlappingPromotionAsync(connection, transaction, null, request.StartDate, request.EndDate, ct);

        var id = Guid.NewGuid();
        DateTimeOffset createdAt;
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO fee_promotions (id, biller_id, start_date, end_date)
            VALUES (@id, @biller, @start, @end)
            RETURNING created_at
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("biller", request.BillerId);
            insert.Parameters.AddWithValue("start", request.StartDate);
            insert.Parameters.AddWithValue("end", request.EndDate);
            await using var r = await insert.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            createdAt = r.GetFieldValue<DateTimeOffset>(0);
        }

        var why = $"{billerCode} {request.StartDate:yyyy-MM-dd}..{request.EndDate:yyyy-MM-dd} ({reason})";
        await AuditWriter.WriteAsync(connection, transaction, adminId.ToString(), "PROMOTION_CREATED", "FeePromotion", id, Truncate(why, 240), ct);
        await transaction.CommitAsync(ct);

        return new PromotionResponse(id, request.BillerId, billerCode, billerName, request.StartDate, request.EndDate, createdAt);
    }

    public async Task<PromotionResponse> UpdatePromotionAsync(Guid adminId, Guid promotionId, PromotionRequest request, CancellationToken ct)
    {
        if (request.EndDate < request.StartDate)
            throw new ConfigException(400, "EndDate must be on or after StartDate.");
        var reason = ValidateReason(request.Reason);

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        Guid oldBillerId; DateOnly oldStart, oldEnd; DateTimeOffset createdAt;
        await using (var lockPromo = new NpgsqlCommand(
            "SELECT biller_id, start_date, end_date, created_at FROM fee_promotions WHERE id = @id FOR UPDATE", connection, transaction))
        {
            lockPromo.Parameters.AddWithValue("id", promotionId);
            await using var r = await lockPromo.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new ConfigException(404, "Promotion was not found.");
            (oldBillerId, oldStart, oldEnd, createdAt) = (r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetFieldValue<DateOnly>(2), r.GetFieldValue<DateTimeOffset>(3));
        }

        string billerCode, billerName;
        await using (var biller = new NpgsqlCommand("SELECT code, name FROM billers WHERE id = @id", connection, transaction))
        {
            biller.Parameters.AddWithValue("id", request.BillerId);
            await using var r = await biller.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new ConfigException(404, "Biller was not found.");
            (billerCode, billerName) = (r.GetString(0), r.GetString(1));
        }

        await EnsureNoOverlappingPromotionAsync(connection, transaction, promotionId, request.StartDate, request.EndDate, ct);

        await using (var update = new NpgsqlCommand("""
            UPDATE fee_promotions SET biller_id = @biller, start_date = @start, end_date = @end WHERE id = @id
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("id", promotionId);
            update.Parameters.AddWithValue("biller", request.BillerId);
            update.Parameters.AddWithValue("start", request.StartDate);
            update.Parameters.AddWithValue("end", request.EndDate);
            await update.ExecuteNonQueryAsync(ct);
        }

        var why = $"{billerCode}: {oldBillerId}/{oldStart:yyyy-MM-dd}..{oldEnd:yyyy-MM-dd} -> {request.StartDate:yyyy-MM-dd}..{request.EndDate:yyyy-MM-dd} ({reason})";
        await AuditWriter.WriteAsync(connection, transaction, adminId.ToString(), "PROMOTION_UPDATED", "FeePromotion", promotionId, Truncate(why, 240), ct);
        await transaction.CommitAsync(ct);

        return new PromotionResponse(promotionId, request.BillerId, billerCode, billerName, request.StartDate, request.EndDate, createdAt);
    }

    public async Task DeletePromotionAsync(Guid adminId, Guid promotionId, string? reasonInput, CancellationToken ct)
    {
        var reason = ValidateReason(reasonInput);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        string detail;
        await using (var del = new NpgsqlCommand("""
            DELETE FROM fee_promotions p
            USING billers b
            WHERE p.id = @id AND b.id = p.biller_id
            RETURNING b.code || ' ' || p.start_date || '..' || p.end_date
            """, connection, transaction))
        {
            del.Parameters.AddWithValue("id", promotionId);
            detail = await del.ExecuteScalarAsync(ct) as string ?? throw new ConfigException(404, "Promotion was not found.");
        }

        await AuditWriter.WriteAsync(connection, transaction, adminId.ToString(), "PROMOTION_DELETED", "FeePromotion", promotionId, Truncate($"{detail} ({reason})", 240), ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task EnsureNoOverlappingPromotionAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid? excludeId, DateOnly start, DateOnly end, CancellationToken ct)
    {
        // D-14: Only one promotion biller at a time. Lock existing rows to prevent concurrent overlapping inserts.
        await using var check = new NpgsqlCommand("""
            SELECT id FROM fee_promotions
            WHERE (@exclude::uuid IS NULL OR id <> @exclude)
              AND start_date <= @end AND end_date >= @start
            FOR UPDATE
            """, connection, transaction);
        check.Parameters.Add(new NpgsqlParameter("exclude", NpgsqlDbType.Uuid) { Value = (object?)excludeId ?? DBNull.Value });
        check.Parameters.AddWithValue("start", start);
        check.Parameters.AddWithValue("end", end);
        if (await check.ExecuteScalarAsync(ct) is not null)
            throw new ConfigException(409, "Another promotion already overlaps these dates. Only one promotion may be active at a time.");
    }

    private static void ValidateMoney(decimal value, string name, bool allowZero)
    {
        if (allowZero ? value < 0m : value <= 0m)
            throw new ConfigException(400, $"{name} must be {(allowZero ? "non-negative" : "greater than zero")}.");
        if (value > 1_000_000_000m || decimal.Round(value, 2) != value)
            throw new ConfigException(400, $"{name} must have at most two decimal places.");
    }

    private static string ValidateReason(string? reason)
    {
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 200)
            throw new ConfigException(400, "A reason (1–200 characters) is required for auditing.");
        return trimmed;
    }

    private static void AddDec(NpgsqlCommand cmd, string name, decimal? value) =>
        cmd.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Numeric) { Value = (object?)value ?? DBNull.Value });

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
