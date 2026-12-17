using System.Security.Cryptography;
using System.Text;

namespace PayLink.Api.Billers;

/// <summary>
/// ElectroCo v2 request signing (a project-defined contract, see docs/electroco-v2.md).
/// Signature = lowercase hex of HMAC-SHA256(secret, canonical), where canonical is five lines joined by LF:
/// METHOD, decoded absolute path, raw query string (including "?", or empty), unix timestamp in seconds,
/// lowercase hex SHA-256 of the exact body bytes (the SHA-256 of nothing for GET).
/// </summary>
public static class ElectroCoRequestSigner
{
    public const string TimestampHeader = "X-ElectroCo-Timestamp";
    public const string SignatureHeader = "X-ElectroCo-Signature";

    public static string BuildCanonicalRequest(string method, string path, string query, long unixSeconds, ReadOnlySpan<byte> body) =>
        string.Join('\n', method.ToUpperInvariant(), path, query, unixSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToHexStringLower(SHA256.HashData(body)));

    public static string Sign(string secret, string canonicalRequest) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(canonicalRequest)));

    public static string Sign(string secret, string method, string path, string query, long unixSeconds, ReadOnlySpan<byte> body) =>
        Sign(secret, BuildCanonicalRequest(method, path, query, unixSeconds, body));
}
