namespace PayLink.Api.Tests;

/// <summary>
/// Marks a test that needs PostgreSQL and a running RabbitMQ. It is skipped (visibly) unless both
/// <c>PAYLINK_TEST_DB</c> and <c>PAYLINK_TEST_RABBITMQ</c> (the broker's host name) are set.
/// When <c>PAYLINK_REQUIRE_INTEGRATION=true</c> (CI) it is never skipped and fails if either is missing.
/// </summary>
public sealed class RequiresRabbitMqFactAttribute : FactAttribute
{
    public RequiresRabbitMqFactAttribute()
    {
        if (!IntegrationEnvironment.Required &&
            (IntegrationEnvironment.Read(RequiresDatabaseFactAttribute.EnvironmentVariable) is null ||
             IntegrationEnvironment.Read("PAYLINK_TEST_RABBITMQ") is null))
            Skip = "Set PAYLINK_TEST_DB and PAYLINK_TEST_RABBITMQ to run this test.";
    }

    public static string? Host => IntegrationEnvironment.ReadForTest("PAYLINK_TEST_RABBITMQ");
    public static string User => IntegrationEnvironment.Read("PAYLINK_TEST_RABBITMQ_USER") ?? "guest";
    public static string Password => IntegrationEnvironment.Read("PAYLINK_TEST_RABBITMQ_PASSWORD") ?? "guest";
}
