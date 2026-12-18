using PayLink.Api.Security;

namespace PayLink.Api.Fees;

public static class AdminConfigEndpoints
{
    public static void MapAdminConfigEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin/config").WithTags("Configuration (admin)");

        group.MapGet("", (HttpRequest http, ActorService actors, AdminConfigService service, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async _ => Results.Ok(await service.GetAllAsync(ct))))
            .WithSummary("ADMIN only. Returns current transaction limits, service fee rules, and promotions.");

        group.MapPut("/limits", (UpdateLimitRequest? body, HttpRequest http, ActorService actors, AdminConfigService service, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor =>
            {
                if (body is null) return Results.BadRequest(new { error = "A JSON request body is required." });
                return Results.Ok(await service.UpdateLimitAsync(actor, body, ct));
            }))
            .WithSummary("ADMIN only. Updates a DAILY, SINGLE_MIN, or SINGLE_MAX limit without redeployment (audited).");

        group.MapPut("/fees/{serviceId:guid}", (Guid serviceId, UpdateFeeRuleRequest? body, HttpRequest http, ActorService actors, AdminConfigService service, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor =>
            {
                if (body is null) return Results.BadRequest(new { error = "A JSON request body is required." });
                return Results.Ok(await service.UpsertFeeRuleAsync(actor, serviceId, body, ct));
            }))
            .WithSummary("ADMIN only. Creates or updates the fee rule for a biller service without redeployment (audited).");

        group.MapPost("/promotions", (PromotionRequest? body, HttpRequest http, ActorService actors, AdminConfigService service, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor =>
            {
                if (body is null) return Results.BadRequest(new { error = "A JSON request body is required." });
                var created = await service.CreatePromotionAsync(actor, body, ct);
                return Results.Created($"/api/admin/config/promotions/{created.Id}", created);
            }))
            .WithSummary("ADMIN only. Schedules a zero-fee promotion for one biller over inclusive Cairo dates (audited).");

        group.MapPut("/promotions/{promotionId:guid}", (Guid promotionId, PromotionRequest? body, HttpRequest http, ActorService actors, AdminConfigService service, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor =>
            {
                if (body is null) return Results.BadRequest(new { error = "A JSON request body is required." });
                return Results.Ok(await service.UpdatePromotionAsync(actor, promotionId, body, ct));
            }))
            .WithSummary("ADMIN only. Updates an existing promotion's biller or dates (audited).");

        group.MapDelete("/promotions/{promotionId:guid}", (Guid promotionId, string? reason, HttpRequest http, ActorService actors, AdminConfigService service, CancellationToken ct) =>
            RunAdminAsync(http, actors, ct, async actor =>
            {
                await service.DeletePromotionAsync(actor, promotionId, reason, ct);
                return Results.NoContent();
            }))
            .WithSummary("ADMIN only. Removes a promotion (reason query parameter required, audited).");
    }

    private static async Task<IResult> RunAdminAsync(HttpRequest http, ActorService actors, CancellationToken ct, Func<Guid, Task<IResult>> action)
    {
        var actor = await actors.RequireRoleAsync(http, ActorService.Admin, ct);
        if (actor.Error is not null) return actor.Error;
        try
        {
            return await action(actor.ActorId!.Value);
        }
        catch (ConfigException e)
        {
            return Results.Json(new { error = e.Message }, statusCode: e.StatusCode);
        }
    }
}
