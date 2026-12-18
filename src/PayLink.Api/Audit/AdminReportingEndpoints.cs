using System.Globalization;
using PayLink.Api.Security;

namespace PayLink.Api.Audit;

public static class AdminReportingEndpoints
{
    private static readonly TimeZoneInfo Cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");

    public static void MapAdminReportingEndpoints(this WebApplication app)
    {
        var admin = app.MapGroup("/api/admin").WithTags("Reporting & Audit (admin)");

        admin.MapGet("/stats/daily", async (string? date, HttpRequest http, ActorService actors, AdminReportingService reporting, CancellationToken ct) =>
        {
            var actor = await actors.RequireRoleAsync(http, ActorService.Admin, ct);
            if (actor.Error is not null) return actor.Error;

            DateOnly businessDate;
            if (string.IsNullOrWhiteSpace(date))
            {
                businessDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Cairo).DateTime);
            }
            else if (!DateOnly.TryParseExact(date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out businessDate))
            {
                return Results.BadRequest(new { error = "Query parameter 'date' must use yyyy-MM-dd format." });
            }

            return Results.Ok(await reporting.GetDailyStatsAsync(businessDate, ct));
        }).WithSummary("ADMIN only. Daily payment totals, fees earned, commissions paid, and failures per biller (FR-28).");

        admin.MapGet("/audit-logs", async (
            string? action, string? entityType, Guid? entityId, string? who, string? from, string? to,
            string? search, int? limit, int? offset,
            HttpRequest http, ActorService actors, AdminReportingService reporting, CancellationToken ct) =>
        {
            var actor = await actors.RequireRoleAsync(http, ActorService.Admin, ct);
            if (actor.Error is not null) return actor.Error;

            DateOnly? fromDate = null, toDate = null;
            if (!string.IsNullOrWhiteSpace(from))
            {
                if (!DateOnly.TryParseExact(from.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    return Results.BadRequest(new { error = "Query parameter 'from' must use yyyy-MM-dd format." });
                fromDate = d;
            }
            if (!string.IsNullOrWhiteSpace(to))
            {
                if (!DateOnly.TryParseExact(to.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    return Results.BadRequest(new { error = "Query parameter 'to' must use yyyy-MM-dd format." });
                toDate = d;
            }
            if (fromDate is not null && toDate is not null && toDate < fromDate)
                return Results.BadRequest(new { error = "'to' date must be on or after 'from' date." });

            return Results.Ok(await reporting.GetAuditLogsAsync(
                action, entityType, entityId, who, fromDate, toDate, search, limit ?? 50, offset ?? 0, ct));
        }).WithSummary("ADMIN only. Filterable, paginated view of the append-only audit log (FR-25).");
    }
}
