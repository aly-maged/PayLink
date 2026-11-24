using Npgsql;

var builder = WebApplication.CreateBuilder(args);

var connectionString =
    builder.Configuration.GetConnectionString("PayLink");

var app = builder.Build();

// Root endpoint
app.MapGet("/", () =>
{
    return Results.Ok(new
    {
        Message = "PayLink API is running"
    });
});

// Database connection test
app.MapGet("/db-test", async () =>
{
    await using var connection = new NpgsqlConnection(connectionString);

    await connection.OpenAsync();

    await using var command = new NpgsqlCommand(
        "SELECT current_database()", connection);

    var databaseName = await command.ExecuteScalarAsync();

    return Results.Ok(new
    {
        Message = "Connected successfully!",
        Database = databaseName
    });
});

app.Run();

// Makes Program accessible to the test project
public partial class Program { }