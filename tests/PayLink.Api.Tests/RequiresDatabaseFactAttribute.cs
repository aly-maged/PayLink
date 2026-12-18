namespace PayLink.Api.Tests;

/// <summary>
/// Marks a test that needs PostgreSQL with all migrations applied. It is skipped (visibly) unless
/// <c>PAYLINK_TEST_DB</c> holds a connection string. When <c>PAYLINK_REQUIRE_INTEGRATION=true</c> (CI) it is never
/// skipped and fails if the variable is missing. Locally run <c>docker compose up -d --wait postgres migrate</c> first.
/// </summary>
public sealed class RequiresDatabaseFactAttribute : FactAttribute
{
    public const string EnvironmentVariable = "PAYLINK_TEST_DB";

    public RequiresDatabaseFactAttribute()
    {
        if (!IntegrationEnvironment.Required && IntegrationEnvironment.Read(EnvironmentVariable) is null)
            Skip = $"Set {EnvironmentVariable} to a PostgreSQL connection string (migrations applied) to run this test.";
    }

    public static string? ConnectionString => IntegrationEnvironment.ReadForTest(EnvironmentVariable);
}
