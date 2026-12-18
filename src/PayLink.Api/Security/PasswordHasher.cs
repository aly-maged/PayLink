using System.Security.Cryptography;

namespace PayLink.Api.Security;

/// <summary>
/// Salted PBKDF2-HMAC-SHA256 password hashing. Stored format: <c>pbkdf2-sha256$iterations$salt$hash</c> (base64).
/// The iteration count is stored with each hash so it can be raised later without breaking old hashes.
/// </summary>
public static class PasswordHasher
{
    private const string Prefix = "pbkdf2-sha256";
    private const int SaltBytes = 16;
    private const int HashBytes = 32;
    public const int DefaultIterations = 210_000;

    public const int MinimumLength = 10;
    public const int MaximumLength = 128;

    public static string Hash(string password, int iterations = DefaultIterations)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"{Prefix}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return false;
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != Prefix || !int.TryParse(parts[1], out var iterations) || iterations < 1) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Returns an error message, or null when the password is acceptable.</summary>
    public static string? Validate(string? password)
    {
        if (string.IsNullOrEmpty(password)) return "Password is required.";
        if (password.Length < MinimumLength) return $"Password must be at least {MinimumLength} characters.";
        if (password.Length > MaximumLength) return $"Password must be at most {MaximumLength} characters.";
        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit)) return "Password must contain at least one letter and one digit.";
        return null;
    }

    /// <summary>A random temporary password (unambiguous characters) that always satisfies <see cref="Validate"/>.</summary>
    public static string GenerateTemporary()
    {
        const string letters = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ";
        const string digits = "23456789";
        var chars = new List<char>();
        for (var i = 0; i < 12; i++) chars.Add(letters[RandomNumberGenerator.GetInt32(letters.Length)]);
        for (var i = 0; i < 4; i++) chars.Add(digits[RandomNumberGenerator.GetInt32(digits.Length)]);
        return new string(chars.OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue)).ToArray());
    }
}
