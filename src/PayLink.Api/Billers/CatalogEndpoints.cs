using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace PayLink.Api.Billers;

public static class CatalogEndpoints
{
    public static void MapCatalogEndpoints(this WebApplication app)
    {
        app.MapGet("/api/billers", async (CatalogService catalog, CancellationToken ct) =>
            Results.Ok(await catalog.ListActiveAsync(ct))).WithTags("Billers");

        // X-Admin-Id names who acted, for the audit log. It is not authentication.
        var admin = app.MapGroup("/api/admin").WithTags("Catalog admin");

        admin.MapPost("/billers", (CreateBillerRequest request, [FromHeader(Name = "X-Admin-Id")] Guid adminId,
            CatalogService catalog, CancellationToken ct) => RunAsync(catalog, adminId, ct, async () =>
                Results.Created("/api/billers", new { id = await catalog.CreateBillerAsync(request, adminId, ct) })));

        admin.MapPut("/billers/{id:guid}", (Guid id, UpdateBillerRequest request, [FromHeader(Name = "X-Admin-Id")] Guid adminId,
            CatalogService catalog, CancellationToken ct) => RunAsync(catalog, adminId, ct, async () =>
            {
                await catalog.UpdateBillerAsync(id, request, adminId, ct);
                return Results.NoContent();
            }));

        admin.MapPost("/billers/{billerId:guid}/services", (Guid billerId, ServiceRequest request,
            [FromHeader(Name = "X-Admin-Id")] Guid adminId, CatalogService catalog, CancellationToken ct) =>
            RunAsync(catalog, adminId, ct, async () =>
                Results.Created("/api/billers", new { id = await catalog.CreateServiceAsync(billerId, request, adminId, ct) })));

        admin.MapPut("/services/{id:guid}", (Guid id, ServiceRequest request, [FromHeader(Name = "X-Admin-Id")] Guid adminId,
            CatalogService catalog, CancellationToken ct) => RunAsync(catalog, adminId, ct, async () =>
            {
                await catalog.UpdateServiceAsync(id, request, adminId, ct);
                return Results.NoContent();
            }));
    }

    private static async Task<IResult> RunAsync(CatalogService catalog, Guid adminId, CancellationToken ct, Func<Task<IResult>> action)
    {
        if (!await catalog.IsAdminAsync(adminId, ct)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            return await action();
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { error = exception.Message });
        }
        catch (KeyNotFoundException exception)
        {
            return Results.NotFound(new { error = exception.Message });
        }
        catch (PostgresException exception) when (exception.SqlState == "23505")
        {
            return Results.Conflict(new { error = "A biller with this code already exists." });
        }
    }
}
