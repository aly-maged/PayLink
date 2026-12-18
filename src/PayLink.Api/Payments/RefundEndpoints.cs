using PayLink.Api.Security;

namespace PayLink.Api.Payments;

public static class RefundEndpoints
{
    public static void MapRefundEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api").WithTags("Refunds (FR-27)");

        api.MapPost("/payments/{paymentId:guid}/refund-requests", (Guid paymentId, CreateRefundRequest? body, HttpRequest http, ActorService actors, RefundService refunds, CancellationToken ct) =>
            RunAsync(async () =>
            {
                var actor = await actors.RequireRoleAsync(http, ActorService.Customer, ct);
                if (actor.Error is not null) return actor.Error;
                if (body is null) return Results.BadRequest(new { error = "A JSON request body is required." });
                var created = await refunds.RequestAsync(actor.ActorId!.Value, paymentId, body, ct);
                return Results.Created($"/api/me/refund-requests", created);
            })).WithSummary("CUSTOMER only. Requests a refund for own COMPLETED payment.");

        api.MapGet("/me/refund-requests", (HttpRequest http, ActorService actors, RefundService refunds, CancellationToken ct) =>
            RunAsync(async () =>
            {
                var actor = await actors.RequireRoleAsync(http, ActorService.Customer, ct);
                if (actor.Error is not null) return actor.Error;
                return Results.Ok(await refunds.ListForCustomerAsync(actor.ActorId!.Value, ct));
            })).WithSummary("CUSTOMER only. Lists own refund requests and their decision status.");

        api.MapGet("/support/refund-requests", (string? status, HttpRequest http, ActorService actors, RefundService refunds, CancellationToken ct) =>
            RunAsync(async () =>
            {
                var actor = await actors.RequireRoleAsync(http, ActorService.Support, ct);
                if (actor.Error is not null) return actor.Error;
                return Results.Ok(await refunds.ListForSupportAsync(status ?? "PENDING", ct));
            })).WithSummary("SUPPORT only. Lists customer refund requests (default PENDING).");

        api.MapPost("/support/refund-requests/{refundId:guid}/approve", (Guid refundId, RefundDecisionRequest? body, HttpRequest http, ActorService actors, RefundService refunds, CancellationToken ct) =>
            RunAsync(async () =>
            {
                var actor = await actors.RequireRoleAsync(http, ActorService.Support, ct);
                if (actor.Error is not null) return actor.Error;
                if (body is null) return Results.BadRequest(new { error = "A JSON request body is required." });
                return Results.Ok(await refunds.DecideAsync(actor.ActorId!.Value, refundId, approve: true, body, ct));
            })).WithSummary("SUPPORT only. Approves a pending refund request and credits the customer wallet.");

        api.MapPost("/support/refund-requests/{refundId:guid}/reject", (Guid refundId, RefundDecisionRequest? body, HttpRequest http, ActorService actors, RefundService refunds, CancellationToken ct) =>
            RunAsync(async () =>
            {
                var actor = await actors.RequireRoleAsync(http, ActorService.Support, ct);
                if (actor.Error is not null) return actor.Error;
                if (body is null) return Results.BadRequest(new { error = "A JSON request body is required." });
                return Results.Ok(await refunds.DecideAsync(actor.ActorId!.Value, refundId, approve: false, body, ct));
            })).WithSummary("SUPPORT only. Declines a pending refund request without moving money.");
    }

    private static async Task<IResult> RunAsync(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (PaymentRequestException e) { return Results.Json(new { error = e.Message }, statusCode: e.StatusCode); }
    }
}
