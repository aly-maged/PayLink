using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PayLink.Api.Security;

public sealed record TokenClaims(Guid UserId, string Role, int TokenVersion, DateTimeOffset ExpiresAt);

/// <summary>
/// Issues and validates HS256 JSON Web Tokens using only the base class library (no third-party package).
/// Validation checks the algorithm header, the HMAC signature in constant time, and the expiry.
/// Whether the user still exists, is active and has a matching token version is checked by <see cref="ActorService"/>.
/// </summary>
public sealed class TokenService
{
    private readonly byte[] key;
    private readonly TimeSpan lifetime;
    private readonly TimeProvider clock;
    private const string HeaderJson = "{\"alg\":\"HS256\",\"typ\":\"JWT\"}";

    public TokenService(IConfiguration configuration, IHostEnvironment environment, ILogger<TokenService> logger, TimeProvider? clock = null)
    {
        var secret = configuration["Auth:JwtSecret"] ?? Environment.GetEnvironmentVariable("PAYLINK_JWT_SECRET");
        if (string.IsNullOrWhiteSpace(secret))
        {
            if (!environment.IsDevelopment())
                throw new InvalidOperationException("PAYLINK_JWT_SECRET (or Auth:JwtSecret) must be set outside Development. Generate one with: openssl rand -base64 48");
            secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
            logger.LogWarning("No JWT secret configured: using a random per-process secret. Tokens stop working when the API restarts.");
        }
        key = Encoding.UTF8.GetBytes(secret);
        if (key.Length < 32) throw new InvalidOperationException("The JWT secret must be at least 32 bytes long.");
        lifetime = TimeSpan.FromMinutes(configuration.GetValue("Auth:TokenMinutes", 60));
        this.clock = clock ?? TimeProvider.System;
    }

    public (string Token, DateTimeOffset ExpiresAt) Issue(Guid userId, string role, int tokenVersion)
    {
        var now = clock.GetUtcNow();
        var expires = now + lifetime;
        var payload = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["sub"] = userId.ToString(),
            ["role"] = role,
            ["tv"] = tokenVersion,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = expires.ToUnixTimeSeconds(),
            ["jti"] = Guid.NewGuid().ToString("N"),
        });
        var unsigned = $"{B64(Encoding.UTF8.GetBytes(HeaderJson))}.{B64(Encoding.UTF8.GetBytes(payload))}";
        return ($"{unsigned}.{B64(Sign(unsigned))}", expires);
    }

    public TokenClaims? Validate(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2048) return null;
        var parts = token.Split('.');
        if (parts.Length != 3) return null;
        try
        {
            using var header = JsonDocument.Parse(FromB64(parts[0]));
            if (header.RootElement.GetProperty("alg").GetString() != "HS256") return null; // rejects "none" and algorithm confusion

            var expected = Sign($"{parts[0]}.{parts[1]}");
            if (!CryptographicOperations.FixedTimeEquals(expected, FromB64(parts[2]))) return null;

            using var payload = JsonDocument.Parse(FromB64(parts[1]));
            var root = payload.RootElement;
            var expires = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("exp").GetInt64());
            if (expires <= clock.GetUtcNow()) return null;
            return new TokenClaims(
                Guid.Parse(root.GetProperty("sub").GetString()!), root.GetProperty("role").GetString()!,
                root.GetProperty("tv").GetInt32(), expires);
        }
        catch (Exception e) when (e is FormatException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private byte[] Sign(string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));
    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] FromB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
