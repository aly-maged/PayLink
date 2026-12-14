using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using PayLink.Api.Audit;

namespace PayLink.Api.Catalog;

public sealed class CatalogService(NpgsqlDataSource dataSource)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // The service-status filter belongs in the JOIN, not the WHERE: a biller whose services are all disabled
    // must still be returned (with an empty service list), not vanish.
    private static string SelectBillersSql(bool includeDisabled) => $"""
        SELECT b.id, b.code, b.name, b.adapter_key, b.status,
               s.id, s.code, s.name, s.input_fields::text, s.min_amount, s.max_amount, s.status
        FROM billers b
        LEFT JOIN biller_services s ON s.biller_id = b.id{(includeDisabled ? "" : " AND s.status = 'ACTIVE'")}
        """;

    /// <summary>All billers with their services. Customers see only active ones; admins see everything.</summary>
    public async Task<IReadOnlyList<BillerResponse>> ListBillersAsync(bool includeDisabled, CancellationToken cancellationToken)
    {
        var sql = SelectBillersSql(includeDisabled)
            + (includeDisabled ? "" : " WHERE b.status = 'ACTIVE'")
            + " ORDER BY b.name, s.name;";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return await ReadBillersAsync(command, cancellationToken);
    }

    public async Task<BillerResponse?> GetBillerAsync(Guid billerId, bool includeDisabled, CancellationToken cancellationToken)
    {
        var sql = SelectBillersSql(includeDisabled)
            + " WHERE b.id = @id"
            + (includeDisabled ? "" : " AND b.status = 'ACTIVE'")
            + " ORDER BY s.name;";
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", billerId);
        return (await ReadBillersAsync(command, cancellationToken)).FirstOrDefault();
    }

    public async Task<BillerResponse> CreateBillerAsync(Guid actorId, CreateBillerRequest request, CancellationToken cancellationToken)
    {
        CatalogValidator.ValidateBiller(request.Code, request.Name, request.AdapterKey);
        var id = Guid.NewGuid();

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var command = new NpgsqlCommand("""
            INSERT INTO billers (id, code, name, adapter_key, status) VALUES (@id, @code, @name, @adapter, 'ACTIVE');
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("code", request.Code);
            command.Parameters.AddWithValue("name", request.Name.Trim());
            command.Parameters.AddWithValue("adapter", request.AdapterKey);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await AuditWriter.WriteAsync(connection, transaction, actorId.ToString(), "BILLER_CREATED", "Biller", id, $"Admin created biller {request.Code}", cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new BillerResponse(id, request.Code, request.Name.Trim(), request.AdapterKey, "ACTIVE", []);
    }

    public async Task<BillerResponse> UpdateBillerAsync(Guid actorId, Guid billerId, UpdateBillerRequest request, CancellationToken cancellationToken)
    {
        CatalogValidator.ValidateBillerDetails(request.Name, request.AdapterKey);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var command = new NpgsqlCommand("""
            UPDATE billers SET name = @name, adapter_key = @adapter, updated_at = now() WHERE id = @id;
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("id", billerId);
            command.Parameters.AddWithValue("name", request.Name.Trim());
            command.Parameters.AddWithValue("adapter", request.AdapterKey);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                throw new KeyNotFoundException("Biller was not found.");
        }
        await AuditWriter.WriteAsync(connection, transaction, actorId.ToString(), "BILLER_UPDATED", "Biller", billerId, "Admin edited biller", cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return (await GetBillerAsync(billerId, includeDisabled: true, cancellationToken))!;
    }

    public async Task<BillerResponse> SetBillerStatusAsync(Guid actorId, Guid billerId, bool active, CancellationToken cancellationToken)
    {
        var status = active ? "ACTIVE" : "DISABLED";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var command = new NpgsqlCommand("UPDATE billers SET status = @status, updated_at = now() WHERE id = @id;", connection, transaction))
        {
            command.Parameters.AddWithValue("id", billerId);
            command.Parameters.AddWithValue("status", status);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                throw new KeyNotFoundException("Biller was not found.");
        }
        await AuditWriter.WriteAsync(connection, transaction, actorId.ToString(), active ? "BILLER_ENABLED" : "BILLER_DISABLED", "Biller", billerId,
            active ? "Admin enabled biller" : "Admin disabled biller", cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return (await GetBillerAsync(billerId, includeDisabled: true, cancellationToken))!;
    }

    public async Task<ServiceResponse> CreateServiceAsync(Guid actorId, Guid billerId, CreateServiceRequest request, CancellationToken cancellationToken)
    {
        var fields = CatalogValidator.ValidateService(request.Code, request.Name, request.InputFields, request.MinAmount, request.MaxAmount);
        var id = Guid.NewGuid();

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var command = new NpgsqlCommand("""
            INSERT INTO biller_services (id, biller_id, code, name, input_fields, min_amount, max_amount, status)
            SELECT @id, b.id, @code, @name, @fields, @min, @max, 'ACTIVE' FROM billers b WHERE b.id = @biller_id;
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("biller_id", billerId);
            command.Parameters.AddWithValue("code", request.Code);
            command.Parameters.AddWithValue("name", request.Name.Trim());
            command.Parameters.Add(new NpgsqlParameter("fields", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(fields, Json) });
            command.Parameters.AddWithValue("min", request.MinAmount);
            command.Parameters.AddWithValue("max", request.MaxAmount);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                throw new KeyNotFoundException("Biller was not found.");
        }
        await AuditWriter.WriteAsync(connection, transaction, actorId.ToString(), "SERVICE_CREATED", "BillerService", id, $"Admin created service {request.Code}", cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new ServiceResponse(id, billerId, request.Code, request.Name.Trim(), fields, request.MinAmount, request.MaxAmount, "ACTIVE");
    }

    public async Task<ServiceResponse> UpdateServiceAsync(Guid actorId, Guid serviceId, UpdateServiceRequest request, CancellationToken cancellationToken)
    {
        var fields = CatalogValidator.ValidateServiceDetails(request.Name, request.InputFields, request.MinAmount, request.MaxAmount);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var command = new NpgsqlCommand("""
            UPDATE biller_services
            SET name = @name, input_fields = @fields, min_amount = @min, max_amount = @max, updated_at = now()
            WHERE id = @id;
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("id", serviceId);
            command.Parameters.AddWithValue("name", request.Name.Trim());
            command.Parameters.Add(new NpgsqlParameter("fields", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(fields, Json) });
            command.Parameters.AddWithValue("min", request.MinAmount);
            command.Parameters.AddWithValue("max", request.MaxAmount);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                throw new KeyNotFoundException("Service was not found.");
        }
        await AuditWriter.WriteAsync(connection, transaction, actorId.ToString(), "SERVICE_UPDATED", "BillerService", serviceId, "Admin edited service", cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return (await GetServiceAsync(connection, serviceId, cancellationToken))!;
    }

    public async Task<ServiceResponse> SetServiceStatusAsync(Guid actorId, Guid serviceId, bool active, CancellationToken cancellationToken)
    {
        var status = active ? "ACTIVE" : "DISABLED";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var command = new NpgsqlCommand("UPDATE biller_services SET status = @status, updated_at = now() WHERE id = @id;", connection, transaction))
        {
            command.Parameters.AddWithValue("id", serviceId);
            command.Parameters.AddWithValue("status", status);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                throw new KeyNotFoundException("Service was not found.");
        }
        await AuditWriter.WriteAsync(connection, transaction, actorId.ToString(), active ? "SERVICE_ENABLED" : "SERVICE_DISABLED", "BillerService", serviceId,
            active ? "Admin enabled service" : "Admin disabled service", cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return (await GetServiceAsync(connection, serviceId, cancellationToken))!;
    }

    private static async Task<ServiceResponse?> GetServiceAsync(NpgsqlConnection connection, Guid serviceId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT id, biller_id, code, name, input_fields::text, min_amount, max_amount, status
            FROM biller_services WHERE id = @id;
            """, connection);
        command.Parameters.AddWithValue("id", serviceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new ServiceResponse(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
            ParseFields(reader.GetString(4)), reader.GetDecimal(5), reader.GetDecimal(6), reader.GetString(7));
    }

    private static async Task<IReadOnlyList<BillerResponse>> ReadBillersAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        var billers = new List<BillerResponse>();
        var services = new Dictionary<Guid, List<ServiceResponse>>();

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var billerId = reader.GetGuid(0);
            if (!services.TryGetValue(billerId, out var list))
            {
                list = [];
                services[billerId] = list;
                billers.Add(new BillerResponse(billerId, reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), list));
            }

            if (!reader.IsDBNull(5))
                list.Add(new ServiceResponse(
                    reader.GetGuid(5), billerId, reader.GetString(6), reader.GetString(7),
                    ParseFields(reader.GetString(8)), reader.GetDecimal(9), reader.GetDecimal(10), reader.GetString(11)));
        }

        return billers;
    }

    private static IReadOnlyList<InputFieldDefinition> ParseFields(string json) =>
        JsonSerializer.Deserialize<List<InputFieldDefinition>>(json, Json) ?? [];
}
