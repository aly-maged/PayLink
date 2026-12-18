namespace PayLink.Api.Tests;

/// <summary>Theory version of <see cref="RequiresDatabaseFactAttribute"/>: skipped (visibly) unless PAYLINK_TEST_DB is set; never skipped when PAYLINK_REQUIRE_INTEGRATION=true.</summary>
public sealed class RequiresDatabaseTheoryAttribute : TheoryAttribute
{
    public RequiresDatabaseTheoryAttribute()
    {
        if (!IntegrationEnvironment.Required && IntegrationEnvironment.Read(RequiresDatabaseFactAttribute.EnvironmentVariable) is null)
            Skip = $"Set {RequiresDatabaseFactAttribute.EnvironmentVariable} to a PostgreSQL connection string (migrations applied) to run this test.";
    }
}
