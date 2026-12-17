using Npgsql;

namespace PayLink.Api.Fees;

public static class FeeRepository
{
    /// <summary>Fee for one service today. <paramref name="today"/> is the Africa/Cairo date (promotion dates are inclusive).</summary>
    public static async Task<decimal> GetFeeAsync(NpgsqlConnection c, Guid serviceId, Guid billerId, decimal amount, DateOnly today, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT strategy, fixed_fee, percentage, minimum_fee, tier_threshold, tier_low_fee, tier_high_fee,
                   EXISTS (SELECT 1 FROM fee_promotions p WHERE p.biller_id = @biller AND @today BETWEEN p.start_date AND p.end_date)
            FROM fee_rules WHERE service_id = @service
            """, c);
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("biller", billerId);
        command.Parameters.AddWithValue("today", today);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("No fee rule is configured for this service.");

        decimal? Value(int i) => reader.IsDBNull(i) ? null : reader.GetDecimal(i);
        var rule = new FeeRule(reader.GetString(0), Value(1), Value(2), Value(3), Value(4), Value(5), Value(6));
        return FeeCalculator.Calculate(rule, amount, reader.GetBoolean(7));
    }
}
