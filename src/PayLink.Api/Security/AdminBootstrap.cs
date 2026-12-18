using Npgsql;
using PayLink.Api.Audit;

namespace PayLink.Api.Security;

/// <summary>
/// Creates the first administrator at startup from PAYLINK_ADMIN_EMAIL / PAYLINK_ADMIN_PASSWORD, but only while the
/// system has no active administrator that can log in. There is no built-in default password: without these
/// variables (and no existing admin) nothing is created and a warning is logged. The password is never logged.
/// The bootstrap admin must change the password at first login.
/// </summary>
public sealed class AdminBootstrap(NpgsqlDataSource dataSource, IConfiguration configuration, ILogger<AdminBootstrap> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        var email = AuthService.NormalizeEmail(configuration["PAYLINK_ADMIN_EMAIL"] ?? configuration["Bootstrap:AdminEmail"]);
        var password = configuration["PAYLINK_ADMIN_PASSWORD"] ?? configuration["Bootstrap:AdminPassword"];
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            // Serialize concurrent API instances starting at the same moment.
            await using (var advisory = new NpgsqlCommand("SELECT pg_advisory_xact_lock(7011001)", connection, transaction))
                await advisory.ExecuteNonQueryAsync(ct);
            await using (var count = new NpgsqlCommand(
                "SELECT count(*) FROM users WHERE role = 'ADMIN' AND status = 'ACTIVE' AND password_hash IS NOT NULL", connection, transaction))
            {
                if ((long)(await count.ExecuteScalarAsync(ct))! > 0) return;
            }
            if (email is null || PasswordHasher.Validate(password) is not null)
            {
                logger.LogWarning("No active administrator exists. Set PAYLINK_ADMIN_EMAIL and PAYLINK_ADMIN_PASSWORD (min {Min} chars, letters and digits) and restart to create the first one.", PasswordHasher.MinimumLength);
                return;
            }
            var id = Guid.NewGuid();
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO users (id, role, email, password_hash, full_name, status, must_change_password)
                VALUES (@id, 'ADMIN', @email, @hash, 'Bootstrap Administrator', 'ACTIVE', true)
                ON CONFLICT DO NOTHING
                """, connection, transaction))
            {
                insert.Parameters.AddWithValue("id", id);
                insert.Parameters.AddWithValue("email", email);
                insert.Parameters.AddWithValue("hash", PasswordHasher.Hash(password!));
                if (await insert.ExecuteNonQueryAsync(ct) == 0)
                {
                    logger.LogWarning("PAYLINK_ADMIN_EMAIL belongs to an existing non-administrator account; no administrator was created.");
                    return;
                }
            }
            await AuditWriter.WriteAsync(connection, transaction, "system", "BOOTSTRAP_ADMIN_CREATED", "User", id, "first administrator from environment configuration", ct);
            await transaction.CommitAsync(ct);
            logger.LogInformation("Bootstrap administrator {Email} created. The password must be changed at first login.", email);
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
        {
            // Startup must not fail just because the database is not reachable yet; the message carries no credentials.
            logger.LogWarning("Administrator bootstrap skipped: {Message}", e.Message);
        }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
