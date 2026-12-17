namespace PayLink.Api.Tests;

/// <summary>
/// Marks a test that needs PostgreSQL and a running RabbitMQ. It is skipped (visibly) unless both
/// <c>PAYLINK_TEST_DB</c> and <c>PAYLINK_TEST_RABBITMQ</c> (the broker's host name) are set.
/// </summary>
public sealed class RequiresRabbitMqFactAttribute : FactAttribute
{
    public RequiresRabbitMqFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(RequiresDatabaseFactAttribute.ConnectionString) || string.IsNullOrWhiteSpace(Host))
            Skip = "Set PAYLINK_TEST_DB and PAYLINK_TEST_RABBITMQ to run this test.";
    }

    public static string? Host => Environment.GetEnvironmentVariable("PAYLINK_TEST_RABBITMQ");
    public static string User => Environment.GetEnvironmentVariable("PAYLINK_TEST_RABBITMQ_USER") ?? "guest";
    public static string Password => Environment.GetEnvironmentVariable("PAYLINK_TEST_RABBITMQ_PASSWORD") ?? "guest";
}
