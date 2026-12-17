using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PayLink.Api.Reconciliation;

public sealed record SettlementRow(int Line, string Reference, decimal Amount, string Status);

public sealed record SettlementParseResult(IReadOnlyList<SettlementRow> Rows, IReadOnlyList<string> Errors, string Sha256);

/// <summary>
/// Settlement file: UTF-8, header <c>reference,amount,status</c>, one payment per line. The amount is the bill
/// amount sent to the biller (without the PayLink fee). Status is SETTLED or FAILED. A file with any invalid
/// line is rejected as a whole.
/// </summary>
public static partial class SettlementCsv
{
    public const int MaxBytes = 1_000_000;
    public const int MaxRows = 10_000;
    private const int MaxErrors = 20;

    [GeneratedRegex("^[A-Z0-9-]{1,40}$")]
    private static partial Regex ReferencePattern();

    public static SettlementParseResult Parse(byte[] content)
    {
        if (content.Length == 0) return Invalid("The file is empty.");
        if (content.Length > MaxBytes) return Invalid($"The file is larger than {MaxBytes} bytes.");

        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return Invalid("The file is not valid UTF-8.");
        }

        // The same file saved with another line ending or a byte order mark is still the same file.
        text = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").TrimEnd('\n');
        var sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        var lines = text.Split('\n');
        if (!string.Equals(lines[0].Replace(" ", ""), "reference,amount,status", StringComparison.OrdinalIgnoreCase))
            return Invalid("The first line must be: reference,amount,status");
        if (lines.Length == 1) return Invalid("The file has no records.");
        if (lines.Length - 1 > MaxRows) return Invalid($"The file has more than {MaxRows} records.");

        var rows = new List<SettlementRow>();
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 1; i < lines.Length && errors.Count < MaxErrors; i++)
        {
            var line = i + 1;
            var fields = lines[i].Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length != 3)
            {
                errors.Add($"Line {line}: expected 3 columns.");
                continue;
            }

            var reference = fields[0].ToUpperInvariant();
            var status = fields[2].ToUpperInvariant();
            if (!ReferencePattern().IsMatch(reference))
                errors.Add($"Line {line}: invalid reference.");
            else if (!decimal.TryParse(fields[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
                || amount <= 0 || amount > 1_000_000_000m || decimal.Round(amount, 2) != amount)
                errors.Add($"Line {line}: amount must be positive with at most two decimal places.");
            else if (status is not ("SETTLED" or "FAILED"))
                errors.Add($"Line {line}: status must be SETTLED or FAILED.");
            else if (!seen.Add(reference))
                errors.Add($"Line {line}: reference appears more than once.");
            else
                rows.Add(new SettlementRow(line, reference, amount, status));
        }

        return new SettlementParseResult(rows, errors, sha);
    }

    private static SettlementParseResult Invalid(string error) => new([], [error], "");
}
