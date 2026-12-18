using Npgsql;

namespace PayLink.Api.Security;

public readonly record struct ActorResult(Guid? ActorId, IResult? Error, string? Role = null);

/// <summary>
/// Authenticates a request from its <c>Authorization: Bearer</c> token and checks the caller's role.
/// The token is only a claim: the user row is read on every request, so a disabled account, a role change, a logout
/// (token_version) or a pending forced password change takes effect immediately. The role is always taken from the
/// database, never from the token.
/// </summary>
public sealed class ActorService(NpgsqlDataSource dataSource, TokenService tokens)
{
    public const string Admin = "ADMIN", Support = "SUPPORT", Customer = "CUSTOMER", Agent = "AGENT";

    public Task<ActorResult> RequireRoleAsync(HttpRequest request, string role, CancellationToken cancellationToken) =>
        RequireAnyRoleAsync(request, cancellationToken, role);

    public async Task<ActorResult> RequireAnyRoleAsync(HttpRequest request, CancellationToken cancellationToken, params string[] roles)
    {
        var actor = await AuthenticateAsync(request, allowPasswordChange: false, cancellationToken);
        if (actor.Error is not null) return actor;
        return roles.Contains(actor.Role)
            ? actor
            : new ActorResult(null, Fail(StatusCodes.Status403Forbidden, $"This action requires one of the roles: {string.Join(", ", roles)}."));
    }

    /// <summary>Any signed-in user. <paramref name="allowPasswordChange"/> lets a user with a temporary password reach the change-password endpoint.</summary>
    public async Task<ActorResult> AuthenticateAsync(HttpRequest request, bool allowPasswordChange, CancellationToken cancellationToken)
    {
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return new ActorResult(null, Fail(StatusCodes.Status401Unauthorized, "Authentication is required. Send 'Authorization: Bearer <token>'."));

        var claims = tokens.Validate(header["Bearer ".Length..].Trim());
        if (claims is null)
            return new ActorResult(null, Fail(StatusCodes.Status401Unauthorized, "The token is invalid or has expired."));

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT role, status, token_version, must_change_password FROM users WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", claims.UserId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken) || reader.GetString(1) != "ACTIVE" || reader.GetInt32(2) != claims.TokenVersion)
            return new ActorResult(null, Fail(StatusCodes.Status401Unauthorized, "The token is invalid or has expired."));

        if (reader.GetBoolean(3) && !allowPasswordChange)
            return new ActorResult(null, Fail(StatusCodes.Status403Forbidden, "You must change your temporary password first (POST /api/auth/change-password)."));

        return new ActorResult(claims.UserId, null, reader.GetString(0));
    }

    private static IResult Fail(int status, string message) => Results.Json(new { error = message }, statusCode: status);
}
