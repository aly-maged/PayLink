using System.Text.RegularExpressions;

namespace PayLink.Api.Catalog;

/// <summary>Pure validation for admin catalog input (no database access, fully unit-tested).</summary>
public static partial class CatalogValidator
{
    private static readonly string[] FieldTypes = ["string", "number"];
    private const int MaxFields = 10;

    [GeneratedRegex("^[A-Z][A-Z0-9_]{1,31}$")]
    private static partial Regex BillerCodePattern();

    [GeneratedRegex("^[A-Z][A-Z0-9_]{1,39}$")]
    private static partial Regex ServiceCodePattern();

    [GeneratedRegex("^[a-z][a-z0-9_]{1,39}$")]
    private static partial Regex AdapterKeyPattern();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,39}$")]
    private static partial Regex FieldNamePattern();

    public static void ValidateBiller(string? code, string? name, string? adapterKey)
    {
        if (code is null || !BillerCodePattern().IsMatch(code))
            throw new ArgumentException("Biller code must be 2-32 characters: capital letters, digits or underscore, starting with a letter.");
        ValidateBillerDetails(name, adapterKey);
    }

    public static void ValidateBillerDetails(string? name, string? adapterKey)
    {
        ValidateName(name);
        if (adapterKey is null || !AdapterKeyPattern().IsMatch(adapterKey))
            throw new ArgumentException("Adapter key must be 2-40 characters: lower-case letters, digits or underscore, starting with a letter.");
    }

    /// <summary>Validates a service definition and returns its normalised input-field list (never null).</summary>
    public static IReadOnlyList<InputFieldDefinition> ValidateService(
        string? code, string? name, IReadOnlyList<InputFieldDefinition>? inputFields, decimal minAmount, decimal maxAmount)
    {
        if (code is null || !ServiceCodePattern().IsMatch(code))
            throw new ArgumentException("Service code must be 2-40 characters: capital letters, digits or underscore, starting with a letter.");
        return ValidateServiceDetails(name, inputFields, minAmount, maxAmount);
    }

    public static IReadOnlyList<InputFieldDefinition> ValidateServiceDetails(
        string? name, IReadOnlyList<InputFieldDefinition>? inputFields, decimal minAmount, decimal maxAmount)
    {
        ValidateName(name);

        if (minAmount <= 0m)
            throw new ArgumentException("Minimum amount must be greater than zero.");
        if (decimal.Round(minAmount, 2) != minAmount || decimal.Round(maxAmount, 2) != maxAmount)
            throw new ArgumentException("Amounts must have no more than two decimal places.");
        if (maxAmount < minAmount)
            throw new ArgumentException("Maximum amount must not be lower than the minimum amount.");

        var fields = inputFields ?? [];
        if (fields.Count > MaxFields)
            throw new ArgumentException($"A service can have at most {MaxFields} input fields.");

        foreach (var field in fields)
        {
            if (field is null || field.Name is null || !FieldNamePattern().IsMatch(field.Name))
                throw new ArgumentException("Input field names must be lower-case letters, digits or underscore, starting with a letter.");
            if (string.IsNullOrWhiteSpace(field.Label) || field.Label.Length > 80)
                throw new ArgumentException($"Input field '{field.Name}' needs a label of at most 80 characters.");
            if (!FieldTypes.Contains(field.Type))
                throw new ArgumentException($"Input field '{field.Name}' has an unsupported type; use string or number.");
            if (field.Pattern is not null)
            {
                if (field.Pattern.Length > 200)
                    throw new ArgumentException($"Input field '{field.Name}' has a pattern longer than 200 characters.");
                try
                {
                    _ = new Regex(field.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100));
                }
                catch (ArgumentException)
                {
                    throw new ArgumentException($"Input field '{field.Name}' has an invalid pattern.");
                }
            }
        }

        if (fields.Select(f => f.Name).Distinct().Count() != fields.Count)
            throw new ArgumentException("Input field names must be unique within a service.");

        return fields;
    }

    private static void ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120)
            throw new ArgumentException("Name is required and must be at most 120 characters.");
    }
}
