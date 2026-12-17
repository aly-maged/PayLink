using System.Globalization;
using PayLink.Api.Security;

namespace PayLink.Api.Reconciliation;

public static class ReconciliationEndpoints
{
    public static void MapReconciliationEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api/support/reconciliation/runs").WithTags("Reconciliation");

        // The request body is the CSV file itself (Content-Type: text/csv).
        api.MapPost("", async (string? billerCode, string? businessDate, HttpRequest http, ActorService actors,
            ReconciliationService service, CancellationToken ct) =>
        {
            var actor = await actors.RequireRoleAsync(http, "SUPPORT", ct);
            if (actor.Error is not null) return actor.Error;
            if (string.IsNullOrWhiteSpace(billerCode)
                || !DateOnly.TryParseExact(businessDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return Results.BadRequest(new { error = "Query parameters billerCode and businessDate (yyyy-MM-dd) are required." });

            if (await ReadLimitedAsync(http.Body, SettlementCsv.MaxBytes, ct) is not { } content)
                return Results.Json(new { error = "The file is too large." }, statusCode: StatusCodes.Status413PayloadTooLarge);

            var result = await service.SubmitAsync(actor.ActorId!.Value, billerCode, date, content, ct);
            var reportUrl = result.RunId is { } id ? $"/api/support/reconciliation/runs/{id}" : null;
            var body = new { id = result.RunId, status = result.Status, reportUrl, errors = result.Errors };
            return result.StatusCode == StatusCodes.Status202Accepted
                ? Results.Accepted(reportUrl, body)
                : Results.Json(body, statusCode: result.StatusCode);
        });

        api.MapGet("/{runId:guid}", async (Guid runId, HttpRequest http, ActorService actors,
            ReconciliationService service, CancellationToken ct) =>
        {
            var actor = await actors.RequireRoleAsync(http, "SUPPORT", ct);
            if (actor.Error is not null) return actor.Error;
            var report = await service.GetReportAsync(runId, ct);
            return report is null ? Results.NotFound(new { error = "Reconciliation run was not found." }) : Results.Ok(report);
        });
    }

    private static async Task<byte[]?> ReadLimitedAsync(Stream body, int limit, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > limit) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
