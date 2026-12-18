namespace PayLink.Api.Tests;

/// <summary>
/// Decides whether integration tests may be skipped. Locally, a test that needs PostgreSQL or RabbitMQ is skipped
/// (visibly) when the service is not configured. When <c>PAYLINK_REQUIRE_INTEGRATION=true</c> (set by CI), nothing is
/// skipped: a missing connection setting makes every dependent test FAIL with a clear message instead of passing silently.
/// </summary>
public static class IntegrationEnvironment
{
    public const string RequireVariable = "PAYLINK_REQUIRE_INTEGRATION";

    public static bool Required =>
        string.Equals(Environment.GetEnvironmentVariable(RequireVariable), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Raw environment value, or null when not set. Never throws.</summary>
    public static string? Read(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>Returns the value, or throws (so the test fails) when integration tests are required but it is missing.</summary>
    public static string? ReadForTest(string name)
    {
        var value = Read(name);
        if (value is null && Required)
            throw new InvalidOperationException(
                $"{name} is not set but {RequireVariable}=true: integration tests must run against real services, not be skipped.");
        return value;
    }
}
