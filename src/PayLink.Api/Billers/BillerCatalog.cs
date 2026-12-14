using Npgsql;

namespace PayLink.Api.Billers;

public sealed record PayableService(string BillerCode, string Category, decimal MinAmount, decimal MaxAmount, IReadOnlyList<string> RequiredFields);

/// <summary>Read side of the Biller Catalog. The admin and list endpoints (FR-6, FR-7) are not built yet.</summary>
public static class BillerCatalog
{
    public static async Task<PayableService?> FindActiveAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, Guid serviceId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT b.code, s.category, s.min_amount, s.max_amount,
                   ARRAY(SELECT f.name::text FROM service_fields f WHERE f.service_id = s.id AND f.required)
            FROM biller_services s JOIN billers b ON b.id = s.biller_id
            WHERE s.id = @id AND s.status = 'ACTIVE' AND b.status = 'ACTIVE';
            """, connection, transaction);
        command.Parameters.AddWithValue("id", serviceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new PayableService(reader.GetString(0), reader.GetString(1), reader.GetDecimal(2),
            reader.GetDecimal(3), reader.GetFieldValue<string[]>(4));
    }
}
