using Npgsql;

namespace PayLink.Api.Security;

public readonly record struct ActorResult(Guid? ActorId, IResult? Error);

/// <summary>
/// Temporary stand-in for authentication (the brief does not require it, README says so): the caller names
/// itself with the <c>X-Actor-Id</c> header and must be a user with the required role. Replace with real
/// authentication before any public exposure.
/// </summary>
public sealed class ActorService(NpgsqlDataSource dataSource)
{
    public const string HeaderName = "X-Actor-Id";

    public async Task<ActorResult> RequireRoleAsync(HttpRequest request, string role, CancellationToken cancellationToken)
    {
        if (!request.Headers.TryGetValue(HeaderName, out var header) || !Guid.TryParse(header.ToString(), out var actorId))
            return new ActorResult(null, Results.Json(new { error = $"Header {HeaderName} with a valid user id is required." }, statusCode: StatusCodes.Status401Unauthorized));

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT role FROM users WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", actorId);
        var actualRole = await command.ExecuteScalarAsync(cancellationToken) as string;

        if (actualRole is null)
            return new ActorResult(null, Results.Json(new { error = "Unknown actor." }, statusCode: StatusCodes.Status401Unauthorized));
        if (actualRole != role)
            return new ActorResult(null, Results.Json(new { error = $"This action requires the {role} role." }, statusCode: StatusCodes.Status403Forbidden));

        return new ActorResult(actorId, null);
    }
}
