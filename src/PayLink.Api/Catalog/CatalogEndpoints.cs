using Npgsql;
using PayLink.Api.Security;

namespace PayLink.Api.Catalog;

public static class CatalogEndpoints
{
    public static void MapCatalogEndpoints(this WebApplication app)
    {
        // FR-7: customers see active billers and the inputs each service requires.
        var billers = app.MapGroup("/api/billers").WithTags("Biller catalog");

        billers.MapGet("", async (CatalogService catalog, CancellationToken cancellationToken) =>
        {
            var result = await catalog.ListBillersAsync(includeDisabled: false, cancellationToken);
            return Results.Ok(result.Select(b => b.ToPublic()));
        });

        billers.MapGet("/{billerId:guid}", async (Guid billerId, CatalogService catalog, CancellationToken cancellationToken) =>
        {
            var result = await catalog.GetBillerAsync(billerId, includeDisabled: false, cancellationToken);
            return result is null ? Results.NotFound(new { error = "Biller was not found." }) : Results.Ok(result.ToPublic());
        });

        // FR-6: admins add, edit and disable billers and services (every action is audited).
        var admin = app.MapGroup("/api/admin").WithTags("Biller catalog (admin)");

        admin.MapGet("/billers", (HttpRequest http, ActorService actors, CatalogService catalog, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async _ => Results.Ok(await catalog.ListBillersAsync(includeDisabled: true, ct))));

        admin.MapPost("/billers", (CreateBillerRequest body, HttpRequest http, ActorService actors, CatalogService catalog, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor =>
            {
                var created = await catalog.CreateBillerAsync(actor, body, ct);
                return Results.Created($"/api/admin/billers/{created.Id}", created);
            }));

        admin.MapPut("/billers/{billerId:guid}", (Guid billerId, UpdateBillerRequest body, HttpRequest http, ActorService actors, CatalogService catalog, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor => Results.Ok(await catalog.UpdateBillerAsync(actor, billerId, body, ct))));

        admin.MapPost("/billers/{billerId:guid}/disable", (Guid billerId, HttpRequest http, ActorService actors, CatalogService catalog, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor => Results.Ok(await catalog.SetBillerStatusAsync(actor, billerId, active: false, ct))));

        admin.MapPost("/billers/{billerId:guid}/enable", (Guid billerId, HttpRequest http, ActorService actors, CatalogService catalog, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor => Results.Ok(await catalog.SetBillerStatusAsync(actor, billerId, active: true, ct))));

        admin.MapPost("/billers/{billerId:guid}/services", (Guid billerId, CreateServiceRequest body, HttpRequest http, ActorService actors, CatalogService catalog, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor =>
            {
                var created = await catalog.CreateServiceAsync(actor, billerId, body, ct);
                return Results.Created($"/api/billers/{billerId}", created);
            }));

        admin.MapPut("/services/{serviceId:guid}", (Guid serviceId, UpdateServiceRequest body, HttpRequest http, ActorService actors, CatalogService catalog, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor => Results.Ok(await catalog.UpdateServiceAsync(actor, serviceId, body, ct))));

        admin.MapPost("/services/{serviceId:guid}/disable", (Guid serviceId, HttpRequest http, ActorService actors, CatalogService catalog, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor => Results.Ok(await catalog.SetServiceStatusAsync(actor, serviceId, active: false, ct))));

        admin.MapPost("/services/{serviceId:guid}/enable", (Guid serviceId, HttpRequest http, ActorService actors, CatalogService catalog, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor => Results.Ok(await catalog.SetServiceStatusAsync(actor, serviceId, active: true, ct))));
    }

    /// <summary>Checks the caller is an ADMIN, runs the action and maps domain errors to HTTP status codes.</summary>
    private static async Task<IResult> RunAdminAsync(
        HttpRequest http, ActorService actors, CancellationToken cancellationToken, Func<Guid, Task<IResult>> action)
    {
        var actor = await actors.RequireRoleAsync(http, "ADMIN", cancellationToken);
        if (actor.Error is not null) return actor.Error;

        try
        {
            return await action(actor.ActorId!.Value);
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
            return Results.Conflict(new { error = "A biller or service with this code already exists." });
        }
    }
}
