using Npgsql;

namespace PayLink.Api.Billers;

public sealed record FieldDto(string Name, string Label, bool Required);
public sealed record ServiceDto(Guid Id, string Name, string Category, decimal MinAmount, decimal MaxAmount, string Status, IReadOnlyList<FieldDto> Fields);
public sealed record BillerDto(Guid Id, string Code, string Name, string Status, IReadOnlyList<ServiceDto> Services);

public sealed record CreateBillerRequest(string Code, string Name, string AdapterKey);
public sealed record UpdateBillerRequest(string Name, string Status);
public sealed record ServiceRequest(string Name, string Category, decimal MinAmount, decimal MaxAmount, string Status, List<FieldDto> Fields);

/// <summary>Biller catalog: list (FR-7) and admin changes (FR-6). Every change is audited.</summary>
public sealed class CatalogService(NpgsqlDataSource dataSource)
{
    public async Task<bool> IsAdminAsync(Guid userId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM users WHERE id = @id AND role = 'ADMIN');", connection);
        command.Parameters.AddWithValue("id", userId);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    public async Task<IReadOnlyList<BillerDto>> ListActiveAsync(CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT b.id, b.code, b.name, b.status, s.id, s.name, s.category, s.min_amount, s.max_amount, s.status,
                   f.name, f.label, f.required
            FROM billers b
            LEFT JOIN biller_services s ON s.biller_id = b.id AND s.status = 'ACTIVE'
            LEFT JOIN service_fields f ON f.service_id = s.id
            WHERE b.status = 'ACTIVE'
            ORDER BY b.code, s.name, s.id, f.name;
            """, connection);
        var rows = new List<(Guid Id, string Code, string Name, string Status, Guid? ServiceId, ServiceDto? Service, FieldDto? Field)>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var service = reader.IsDBNull(4) ? null : new ServiceDto(reader.GetGuid(4), reader.GetString(5),
                reader.GetString(6), reader.GetDecimal(7), reader.GetDecimal(8), reader.GetString(9), []);
            var field = reader.IsDBNull(10) ? null : new FieldDto(reader.GetString(10), reader.GetString(11), reader.GetBoolean(12));
            rows.Add((reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), service?.Id, service, field));
        }

        return rows.GroupBy(r => r.Id).Select(b => new BillerDto(b.Key, b.First().Code, b.First().Name, b.First().Status,
            b.Where(r => r.Service is not null).GroupBy(r => r.ServiceId)
                .Select(s => s.First().Service! with { Fields = s.Where(r => r.Field is not null).Select(r => r.Field!).ToList() })
                .ToList())).ToList();
    }

    public async Task<Guid> CreateBillerAsync(CreateBillerRequest request, Guid adminId, CancellationToken ct)
    {
        Require(request.Code, "Code", 32);
        Require(request.Name, "Name", 160);
        Require(request.AdapterKey, "AdapterKey", 64);
        var id = Guid.NewGuid();
        await ChangeAsync(adminId, "BILLER_CREATED", "Biller", id, ct, async (connection, transaction) =>
        {
            await using var command = new NpgsqlCommand(
                "INSERT INTO billers (id, code, name, adapter_key) VALUES (@id, @code, @name, @adapter);", connection, transaction);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("code", request.Code.Trim().ToUpperInvariant());
            command.Parameters.AddWithValue("name", request.Name.Trim());
            command.Parameters.AddWithValue("adapter", request.AdapterKey.Trim());
            await command.ExecuteNonQueryAsync(ct);
        });
        return id;
    }

    public async Task UpdateBillerAsync(Guid id, UpdateBillerRequest request, Guid adminId, CancellationToken ct)
    {
        Require(request.Name, "Name", 160);
        RequireStatus(request.Status);
        await ChangeAsync(adminId, "BILLER_UPDATED", "Biller", id, ct, async (connection, transaction) =>
        {
            await using var command = new NpgsqlCommand(
                "UPDATE billers SET name = @name, status = @status WHERE id = @id;", connection, transaction);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("name", request.Name.Trim());
            command.Parameters.AddWithValue("status", request.Status);
            if (await command.ExecuteNonQueryAsync(ct) == 0) throw new KeyNotFoundException("Biller was not found.");
        });
    }

    public async Task<Guid> CreateServiceAsync(Guid billerId, ServiceRequest request, Guid adminId, CancellationToken ct)
    {
        Validate(request);
        var id = Guid.NewGuid();
        await ChangeAsync(adminId, "SERVICE_CREATED", "BillerService", id, ct, async (connection, transaction) =>
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO biller_services (id, biller_id, name, category, min_amount, max_amount, status)
                SELECT @id, id, @name, @category, @min, @max, @status FROM billers WHERE id = @biller;
                """, connection, transaction);
            Bind(command, id, request);
            command.Parameters.AddWithValue("biller", billerId);
            command.Parameters.AddWithValue("category", request.Category);
            if (await command.ExecuteNonQueryAsync(ct) == 0) throw new KeyNotFoundException("Biller was not found.");
            await SaveFieldsAsync(connection, transaction, id, request.Fields, ct);
        });
        return id;
    }

    /// <summary>The category cannot change, because it decides the fee rule.</summary>
    public async Task UpdateServiceAsync(Guid id, ServiceRequest request, Guid adminId, CancellationToken ct)
    {
        Validate(request);
        await ChangeAsync(adminId, "SERVICE_UPDATED", "BillerService", id, ct, async (connection, transaction) =>
        {
            await using var command = new NpgsqlCommand("""
                UPDATE biller_services SET name = @name, min_amount = @min, max_amount = @max, status = @status
                WHERE id = @id;
                """, connection, transaction);
            Bind(command, id, request);
            if (await command.ExecuteNonQueryAsync(ct) == 0) throw new KeyNotFoundException("Service was not found.");
            await SaveFieldsAsync(connection, transaction, id, request.Fields, ct);
        });
    }

    private async Task ChangeAsync(Guid adminId, string action, string entityType, Guid entityId, CancellationToken ct,
        Func<NpgsqlConnection, NpgsqlTransaction, Task> change)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await change(connection, transaction);
        await using var audit = new NpgsqlCommand("""
            INSERT INTO audit_logs (id, who, why, action, entity_type, entity_id)
            VALUES (@id, @who, 'admin request', @action, @type, @entity);
            """, connection, transaction);
        audit.Parameters.AddWithValue("id", Guid.NewGuid());
        audit.Parameters.AddWithValue("who", adminId.ToString());
        audit.Parameters.AddWithValue("action", action);
        audit.Parameters.AddWithValue("type", entityType);
        audit.Parameters.AddWithValue("entity", entityId);
        await audit.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static void Bind(NpgsqlCommand command, Guid id, ServiceRequest request)
    {
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("name", request.Name.Trim());
        command.Parameters.AddWithValue("min", request.MinAmount);
        command.Parameters.AddWithValue("max", request.MaxAmount);
        command.Parameters.AddWithValue("status", request.Status);
    }

    private static async Task SaveFieldsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid serviceId, List<FieldDto> fields, CancellationToken ct)
    {
        await using (var delete = new NpgsqlCommand("DELETE FROM service_fields WHERE service_id = @id;", connection, transaction))
        {
            delete.Parameters.AddWithValue("id", serviceId);
            await delete.ExecuteNonQueryAsync(ct);
        }

        foreach (var field in fields)
        {
            await using var insert = new NpgsqlCommand(
                "INSERT INTO service_fields (service_id, name, label, required) VALUES (@id, @name, @label, @required);",
                connection, transaction);
            insert.Parameters.AddWithValue("id", serviceId);
            insert.Parameters.AddWithValue("name", field.Name);
            insert.Parameters.AddWithValue("label", field.Label);
            insert.Parameters.AddWithValue("required", field.Required);
            await insert.ExecuteNonQueryAsync(ct);
        }
    }

    private static void Require(string? value, string name, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > max)
            throw new ArgumentException($"{name} is required, at most {max} characters.");
    }

    private static void RequireStatus(string? status)
    {
        if (status is not ("ACTIVE" or "DISABLED")) throw new ArgumentException("Status must be ACTIVE or DISABLED.");
    }

    private static void Validate(ServiceRequest request)
    {
        Require(request.Name, "Name", 160);
        RequireStatus(request.Status);
        if (request.Category is not ("ELECTRICITY" or "WATER" or "MOBILE" or "INTERNET"))
            throw new ArgumentException("Category must be ELECTRICITY, WATER, MOBILE or INTERNET.");
        if (request.MinAmount <= 0 || request.MaxAmount < request.MinAmount || request.MaxAmount > 1_000_000_000m)
            throw new ArgumentException("Amounts must satisfy 0 < minAmount <= maxAmount <= 1,000,000,000.");
        if (request.Fields is null) throw new ArgumentException("Fields is required (it may be empty).");
        foreach (var field in request.Fields)
        {
            Require(field.Name, "Field name", 64);
            Require(field.Label, "Field label", 160);
        }

        if (request.Fields.Select(f => f.Name).Distinct().Count() != request.Fields.Count)
            throw new ArgumentException("Field names must be unique.");
    }
}
