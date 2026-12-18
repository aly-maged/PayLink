using System.Text.RegularExpressions;
using Npgsql;
using PayLink.Api.Audit;

namespace PayLink.Api.Security;

public sealed record RegisterRequest(string? Email, string? Password, string? FullName, string? PhoneNumber);
public sealed record LoginRequest(string? Email, string? Password);
public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
public sealed record CreateStaffRequest(string? FullName, string? Email, string? Role, string? InitialPassword, string? Status);
public sealed record UpdateStaffRequest(string? FullName, string? Role, string? Status, string? Reason);

public sealed record RegisterResponse(Guid UserId, Guid WalletId, string Email, string Role, string VerificationLevel);
public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, Guid UserId, string Role, string FullName, bool MustChangePassword);
public sealed record ProfileResponse(Guid Id, string? Email, string FullName, string Role, string? PhoneNumber, string? VerificationLevel,
    string Status, Guid? WalletId, bool MustChangePassword, DateTimeOffset? BlockedUntil, DateTimeOffset CreatedAt);
public sealed record StaffResponse(Guid Id, string Email, string FullName, string Role, string Status, DateTimeOffset? LastLoginAt, DateTimeOffset CreatedAt);
public sealed record CreateStaffResponse(StaffResponse Staff, string? TemporaryPassword);

/// <summary>A request the auth module refuses; mapped to an HTTP status by the endpoints.</summary>
public sealed class AuthException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed partial class AuthService(NpgsqlDataSource dataSource, TokenService tokens, IConfiguration configuration)
{
    private static readonly string[] StaffRoles = ["ADMIN", "SUPPORT", "AGENT"];
    private static readonly Lazy<string> DummyHash = new(() => PasswordHasher.Hash("not-a-real-password-1"));

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]{2,}$")]
    private static partial Regex EmailPattern();

    public static string? NormalizeEmail(string? email)
    {
        var value = email?.Trim().ToLowerInvariant();
        return value is { Length: > 0 and <= 254 } && EmailPattern().IsMatch(value) ? value : null;
    }

    // ---------- customers ----------

    /// <summary>FR-1. The role and verification level are fixed here: nothing in the request can choose them.</summary>
    public async Task<RegisterResponse> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        var email = NormalizeEmail(request.Email) ?? throw new AuthException(400, "A valid email address is required.");
        if (PasswordHasher.Validate(request.Password) is { } passwordError) throw new AuthException(400, passwordError);
        if (string.IsNullOrWhiteSpace(request.FullName) || request.FullName.Trim().Length > 160)
            throw new AuthException(400, "Full name is required (at most 160 characters).");
        var phone = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim();
        if (phone is { Length: > 32 }) throw new AuthException(400, "Phone number is too long.");

        var userId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var hash = PasswordHasher.Hash(request.Password!);
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO users (id, role, email, password_hash, phone_number, full_name, verification_level)
                VALUES (@id, 'CUSTOMER', @email, @hash, @phone, @name, 'BASIC');
                """, connection, transaction))
            {
                insert.Parameters.AddWithValue("id", userId);
                insert.Parameters.AddWithValue("email", email);
                insert.Parameters.AddWithValue("hash", hash);
                insert.Parameters.AddWithValue("phone", (object?)phone ?? DBNull.Value);
                insert.Parameters.AddWithValue("name", request.FullName.Trim());
                await insert.ExecuteNonQueryAsync(ct);
            }
            await InsertWalletAsync(connection, transaction, walletId, userId, ct);
            await AuditWriter.WriteAsync(connection, transaction, userId.ToString(), "CUSTOMER_REGISTERED", "User", userId, "self registration, BASIC verification", ct);
            await transaction.CommitAsync(ct);
        }
        catch (PostgresException e) when (e.SqlState == "23505")
        {
            throw new AuthException(409, e.ConstraintName?.Contains("phone") == true
                ? "This phone number is already registered." : "This email address is already registered.");
        }
        return new RegisterResponse(userId, walletId, email, "CUSTOMER", "BASIC");
    }

    // ---------- login / logout / password ----------

    public async Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        const string generic = "Invalid email or password.";
        var email = NormalizeEmail(request.Email);
        if (email is null || string.IsNullOrEmpty(request.Password) || request.Password.Length > PasswordHasher.MaximumLength)
            throw new AuthException(401, generic);

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        Guid id = default; string role = "", name = "", status = ""; string? hash = null; DateTimeOffset? lockedUntil = null; int version = 0; bool mustChange = false;
        bool found;
        await using (var select = new NpgsqlCommand("""
            SELECT id, role, full_name, status, password_hash, locked_until, token_version, must_change_password
            FROM users WHERE lower(email) = @email
            """, connection))
        {
            select.Parameters.AddWithValue("email", email);
            await using var reader = await select.ExecuteReaderAsync(ct);
            found = await reader.ReadAsync(ct);
            if (found)
            {
                id = reader.GetGuid(0); role = reader.GetString(1); name = reader.GetString(2); status = reader.GetString(3);
                hash = reader.IsDBNull(4) ? null : reader.GetString(4);
                lockedUntil = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5);
                version = reader.GetInt32(6); mustChange = reader.GetBoolean(7);
            }
        }

        // Always do one hash verification so an unknown email costs the same time as a wrong password.
        var passwordOk = PasswordHasher.Verify(request.Password, found ? hash : DummyHash.Value);
        if (!found || hash is null || status != "ACTIVE") throw new AuthException(401, generic);

        if (lockedUntil is { } until && until > DateTimeOffset.UtcNow)
            throw new AuthException(429, "Too many failed attempts. This account is temporarily locked; try again later.");

        if (!passwordOk)
        {
            await RecordFailureAsync(connection, id, ct);
            throw new AuthException(401, generic);
        }

        await using (var ok = new NpgsqlCommand(
            "UPDATE users SET failed_login_count = 0, locked_until = NULL, last_login_at = now() WHERE id = @id", connection))
        {
            ok.Parameters.AddWithValue("id", id);
            await ok.ExecuteNonQueryAsync(ct);
        }
        var (token, expires) = tokens.Issue(id, role, version);
        return new LoginResponse(token, expires, id, role, name, mustChange);
    }

    /// <summary>The failure counter is incremented in one atomic statement; reaching the limit locks the account.</summary>
    private async Task RecordFailureAsync(NpgsqlConnection connection, Guid userId, CancellationToken ct)
    {
        var max = configuration.GetValue("Auth:MaxFailedLogins", 5);
        var minutes = configuration.GetValue("Auth:LockoutMinutes", 15);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var update = new NpgsqlCommand("""
            UPDATE users SET failed_login_count = failed_login_count + 1,
                locked_until = CASE WHEN failed_login_count + 1 >= @max THEN now() + make_interval(mins => @minutes) ELSE locked_until END
            WHERE id = @id RETURNING failed_login_count >= @max
            """, connection, transaction);
        update.Parameters.AddWithValue("id", userId);
        update.Parameters.AddWithValue("max", max);
        update.Parameters.AddWithValue("minutes", minutes);
        var lockedNow = (bool)(await update.ExecuteScalarAsync(ct) ?? false);
        if (lockedNow)
            await AuditWriter.WriteAsync(connection, transaction, "system", "ACCOUNT_LOCKED_OUT", "User", userId, $"{max} failed logins", ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Invalidates every token issued so far to this user.</summary>
    public async Task LogoutAsync(Guid userId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("UPDATE users SET token_version = token_version + 1, updated_at = now() WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", userId);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<LoginResponse> ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct)
    {
        if (PasswordHasher.Validate(request.NewPassword) is { } error) throw new AuthException(400, error);
        if (string.IsNullOrEmpty(request.CurrentPassword)) throw new AuthException(400, "The current password is required.");
        if (request.CurrentPassword == request.NewPassword) throw new AuthException(400, "The new password must differ from the current one.");

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        string? hash; string role, name;
        await using (var select = new NpgsqlCommand("SELECT password_hash, role, full_name FROM users WHERE id = @id FOR UPDATE", connection, transaction))
        {
            select.Parameters.AddWithValue("id", userId);
            await using var reader = await select.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) throw new AuthException(401, "Unknown user.");
            hash = reader.IsDBNull(0) ? null : reader.GetString(0); role = reader.GetString(1); name = reader.GetString(2);
        }
        if (!PasswordHasher.Verify(request.CurrentPassword, hash)) throw new AuthException(400, "The current password is incorrect.");

        int version;
        await using (var update = new NpgsqlCommand("""
            UPDATE users SET password_hash = @hash, must_change_password = false, token_version = token_version + 1, updated_at = now()
            WHERE id = @id RETURNING token_version
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("id", userId);
            update.Parameters.AddWithValue("hash", PasswordHasher.Hash(request.NewPassword!));
            version = (int)(await update.ExecuteScalarAsync(ct))!;
        }
        await AuditWriter.WriteAsync(connection, transaction, userId.ToString(), "PASSWORD_CHANGED", "User", userId, "user changed own password", ct);
        await transaction.CommitAsync(ct);
        var (token, expires) = tokens.Issue(userId, role, version);
        return new LoginResponse(token, expires, userId, role, name, false);
    }

    public async Task<ProfileResponse?> GetProfileAsync(Guid userId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT u.id, u.email, u.full_name, u.role, u.phone_number, u.verification_level, u.status, w.id, u.must_change_password, u.blocked_until, u.created_at
            FROM users u LEFT JOIN wallets w ON w.user_id = u.id WHERE u.id = @id
            """, connection);
        command.Parameters.AddWithValue("id", userId);
        await using var r = await command.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        var role = r.GetString(3);
        return new ProfileResponse(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), role,
            r.IsDBNull(4) ? null : r.GetString(4), role == "CUSTOMER" ? r.GetString(5) : null, r.GetString(6),
            r.IsDBNull(7) ? null : r.GetGuid(7), r.GetBoolean(8),
            r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9), r.GetFieldValue<DateTimeOffset>(10));
    }

    // ---------- staff management (admin only) ----------

    public async Task<CreateStaffResponse> CreateStaffAsync(Guid actorId, CreateStaffRequest request, CancellationToken ct)
    {
        var email = NormalizeEmail(request.Email) ?? throw new AuthException(400, "A valid email address is required.");
        if (string.IsNullOrWhiteSpace(request.FullName) || request.FullName.Trim().Length > 160) throw new AuthException(400, "Full name is required (at most 160 characters).");
        var role = request.Role?.Trim().ToUpperInvariant();
        if (role is null || !StaffRoles.Contains(role)) throw new AuthException(400, "Role must be ADMIN, SUPPORT or AGENT.");
        var status = request.Status?.Trim().ToUpperInvariant() ?? "ACTIVE";
        if (status is not ("ACTIVE" or "DISABLED")) throw new AuthException(400, "Status must be ACTIVE or DISABLED.");

        // Either the admin chooses the initial password, or a random one is generated and shown exactly once.
        string? generated = null;
        var password = request.InitialPassword;
        if (string.IsNullOrEmpty(password)) password = generated = PasswordHasher.GenerateTemporary();
        else if (PasswordHasher.Validate(password) is { } passwordError) throw new AuthException(400, passwordError);

        var id = Guid.NewGuid();
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO users (id, role, email, password_hash, full_name, status, must_change_password, verification_level)
                VALUES (@id, @role, @email, @hash, @name, @status, true, 'BASIC');
                """, connection, transaction))
            {
                insert.Parameters.AddWithValue("id", id);
                insert.Parameters.AddWithValue("role", role);
                insert.Parameters.AddWithValue("email", email);
                insert.Parameters.AddWithValue("hash", PasswordHasher.Hash(password));
                insert.Parameters.AddWithValue("name", request.FullName.Trim());
                insert.Parameters.AddWithValue("status", status);
                await insert.ExecuteNonQueryAsync(ct);
            }
            if (role == "AGENT") await InsertWalletAsync(connection, transaction, Guid.NewGuid(), id, ct);
            // The audit text never contains the password.
            await AuditWriter.WriteAsync(connection, transaction, actorId.ToString(), "STAFF_CREATED", "User", id, $"role={role}, status={status}", ct);
            await transaction.CommitAsync(ct);
        }
        catch (PostgresException e) when (e.SqlState == "23505")
        {
            throw new AuthException(409, "This email address is already registered.");
        }
        return new CreateStaffResponse(new StaffResponse(id, email, request.FullName.Trim(), role, status, null, DateTimeOffset.UtcNow), generated);
    }

    public async Task<IReadOnlyList<StaffResponse>> ListStaffAsync(CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT id, email, full_name, role, status, last_login_at, created_at FROM users
            WHERE role IN ('ADMIN','SUPPORT','AGENT') AND email IS NOT NULL ORDER BY created_at
            """, connection);
        await using var r = await command.ExecuteReaderAsync(ct);
        var list = new List<StaffResponse>();
        while (await r.ReadAsync(ct))
            list.Add(new StaffResponse(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5), r.GetFieldValue<DateTimeOffset>(6)));
        return list;
    }

    public async Task<StaffResponse> UpdateStaffAsync(Guid actorId, Guid staffId, UpdateStaffRequest request, CancellationToken ct)
    {
        var newRole = request.Role?.Trim().ToUpperInvariant();
        if (newRole is not null && !StaffRoles.Contains(newRole)) throw new AuthException(400, "Role must be ADMIN, SUPPORT or AGENT.");
        var newStatus = request.Status?.Trim().ToUpperInvariant();
        if (newStatus is not null and not ("ACTIVE" or "DISABLED")) throw new AuthException(400, "Status must be ACTIVE or DISABLED.");
        if (request.FullName is not null && (string.IsNullOrWhiteSpace(request.FullName) || request.FullName.Trim().Length > 160))
            throw new AuthException(400, "Full name must not be empty (at most 160 characters).");
        if (newRole is null && newStatus is null && request.FullName is null) throw new AuthException(400, "Nothing to change.");
        if ((newRole is not null || newStatus == "DISABLED") && string.IsNullOrWhiteSpace(request.Reason))
            throw new AuthException(400, "A reason is required to change a role or disable an account.");

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        // Lock every active administrator row first: two admins demoting each other at the same moment cannot both pass the check.
        var activeAdmins = new List<Guid>();
        await using (var lockAdmins = new NpgsqlCommand(
            "SELECT id FROM users WHERE role = 'ADMIN' AND status = 'ACTIVE' AND password_hash IS NOT NULL ORDER BY id FOR UPDATE", connection, transaction))
        {
            await using var r = await lockAdmins.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) activeAdmins.Add(r.GetGuid(0));
        }

        string oldRole, oldStatus;
        await using (var select = new NpgsqlCommand("SELECT role, status FROM users WHERE id = @id AND role IN ('ADMIN','SUPPORT','AGENT') FOR UPDATE", connection, transaction))
        {
            select.Parameters.AddWithValue("id", staffId);
            await using var r = await select.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new AuthException(404, "Staff account was not found.");
            oldRole = r.GetString(0); oldStatus = r.GetString(1);
        }

        var role = newRole ?? oldRole;
        var status = newStatus ?? oldStatus;
        var removesAdmin = oldRole == "ADMIN" && oldStatus == "ACTIVE" && (role != "ADMIN" || status != "ACTIVE");
        if (removesAdmin && activeAdmins.Count(a => a != staffId) == 0)
            throw new AuthException(409, "This is the last active administrator and cannot be disabled or demoted.");

        var credentialsChange = role != oldRole || status != oldStatus;
        await using (var update = new NpgsqlCommand($"""
            UPDATE users SET role = @role, status = @status, full_name = COALESCE(@name, full_name), updated_at = now(),
                token_version = token_version + {(credentialsChange ? 1 : 0)}
            WHERE id = @id
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("id", staffId);
            update.Parameters.AddWithValue("role", role);
            update.Parameters.AddWithValue("status", status);
            update.Parameters.AddWithValue("name", request.FullName is null ? DBNull.Value : request.FullName.Trim());
            await update.ExecuteNonQueryAsync(ct);
        }
        if (role == "AGENT" && oldRole != "AGENT")
        {
            await using var wallet = new NpgsqlCommand(
                "INSERT INTO wallets (id, user_id, currency) SELECT @wid, @uid, 'EGP' WHERE NOT EXISTS (SELECT 1 FROM wallets WHERE user_id = @uid)", connection, transaction);
            wallet.Parameters.AddWithValue("wid", Guid.NewGuid());
            wallet.Parameters.AddWithValue("uid", staffId);
            await wallet.ExecuteNonQueryAsync(ct);
        }

        var why = string.IsNullOrWhiteSpace(request.Reason) ? "profile update" : request.Reason.Trim();
        if (role != oldRole) await AuditWriter.WriteAsync(connection, transaction, actorId.ToString(), "STAFF_ROLE_CHANGED", "User", staffId, $"{oldRole} -> {role}: {why}", ct);
        if (status != oldStatus) await AuditWriter.WriteAsync(connection, transaction, actorId.ToString(), status == "DISABLED" ? "STAFF_DISABLED" : "STAFF_ENABLED", "User", staffId, why, ct);
        if (request.FullName is not null) await AuditWriter.WriteAsync(connection, transaction, actorId.ToString(), "STAFF_UPDATED", "User", staffId, "name changed", ct);
        await transaction.CommitAsync(ct);

        return (await ListStaffAsync(ct)).First(s => s.Id == staffId);
    }

    private static async Task InsertWalletAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid walletId, Guid userId, CancellationToken ct)
    {
        await using var wallet = new NpgsqlCommand("INSERT INTO wallets (id, user_id, currency) VALUES (@w, @u, 'EGP')", connection, transaction);
        wallet.Parameters.AddWithValue("w", walletId);
        wallet.Parameters.AddWithValue("u", userId);
        await wallet.ExecuteNonQueryAsync(ct);
    }
}
