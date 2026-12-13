using Npgsql;

namespace PayLink.Api.Audit;

/// <summary>
/// The single place that appends to <c>audit_logs</c> (FR-25, NFR-5). Modules call this inside the same
/// transaction as the change they audit, so a change and its audit row commit together or not at all.
/// </summary>
public static class AuditWriter
{
    public static async Task WriteAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string who,
        string action, string entityType, Guid entityId, string why, CancellationToken cancellationToken,
        Guid? ledgerEntryId = null)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO audit_logs (id, who, "when", why, action, entity_type, entity_id, ledger_entry_id)
            VALUES (@id, @who, now(), @why, @action, @entity_type, @entity_id, @ledger_entry_id);
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("who", who);
        command.Parameters.AddWithValue("why", why);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("entity_type", entityType);
        command.Parameters.AddWithValue("entity_id", entityId);
        command.Parameters.Add(new NpgsqlParameter("ledger_entry_id", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)ledgerEntryId ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
