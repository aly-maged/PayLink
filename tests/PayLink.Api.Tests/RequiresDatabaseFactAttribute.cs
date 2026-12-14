namespace PayLink.Api.Tests;

/// <summary>
/// Marks a test that needs PostgreSQL with all migrations applied. It is skipped (visibly) unless
/// <c>PAYLINK_TEST_DB</c> holds a connection string. CI sets it; locally run
/// <c>docker compose up -d --wait postgres migrate</c> first.
/// </summary>
public sealed class RequiresDatabaseFactAttribute : FactAttribute
{
    public const string EnvironmentVariable = "PAYLINK_TEST_DB";

    public RequiresDatabaseFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
            Skip = $"Set {EnvironmentVariable} to a PostgreSQL connection string (migrations applied) to run this test.";
    }

    public static string? ConnectionString => Environment.GetEnvironmentVariable(EnvironmentVariable);
}
