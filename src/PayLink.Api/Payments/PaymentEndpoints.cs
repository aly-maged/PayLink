using Npgsql;
using PayLink.Api.Audit;
using PayLink.Api.Billers;
using PayLink.Api.Security;
using PayLink.Api.Wallets;

namespace PayLink.Api.Payments;

public static class PaymentEndpoints
{
    public static void MapPaymentEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api").WithTags("Payments");

        api.MapPost("/bills/inquiry", (InquiryRequest? body, HttpRequest http, ActorService actors, PaymentService payments, CancellationToken ct) =>
            RunAsync(async () =>
            {
                var actor = await actors.RequireAnyRoleAsync(http, ct, ActorService.Customer, ActorService.Agent);
                if (actor.Error is not null) return actor.Error;
                if (body is null) return Results.BadRequest(new { error = "A JSON request body is required." });
                return Results.Ok(await payments.InquireAsync(body, ct));
            }));

        api.MapPost("/payments", (PayRequest? body, HttpRequest http, ActorService actors, PaymentService payments, CancellationToken ct) =>
            RunAsync(async () =>
            {
                var actor = await actors.RequireRoleAsync(http, "CUSTOMER", ct);
                if (actor.Error is not null) return actor.Error;
                if (body is null) return Results.BadRequest(new { error = "A JSON request body is required." });
                var (payment, created) = await payments.PayAsync(actor.ActorId!.Value, http.Headers["Idempotency-Key"], body, ct);
                return created ? Results.Created($"/api/payments/{payment.Id}", payment) : Results.Ok(payment);
            }));

        api.MapGet("/payments/{id:guid}", async (Guid id, HttpRequest http, ActorService actors, PaymentService payments, CancellationToken ct) =>
        {
            var actor = await actors.RequireAnyRoleAsync(http, ct, ActorService.Customer, ActorService.Agent);
            if (actor.Error is not null) return actor.Error;
            var payment = await payments.GetAsync(id, ct);
            if (payment is null) return Results.NotFound(new { error = "Payment was not found." });
            var allowed = actor.Role == ActorService.Customer
                ? payment.CustomerId == actor.ActorId
                : payment.AgentId == actor.ActorId;
            return allowed ? Results.Ok(payment) : Results.NotFound(new { error = "Payment was not found." });
        });

        api.MapPost("/agent/payments", (AgentPayRequest? body, HttpRequest http, ActorService actors, PaymentService payments, CancellationToken ct) =>
            RunAsync(async () =>
            {
                var actor = await actors.RequireRoleAsync(http, ActorService.Agent, ct);
                if (actor.Error is not null) return actor.Error;
                if (body is null) return Results.BadRequest(new { error = "A JSON request body is required." });
                var (payment, created) = await payments.PayAsAgentAsync(actor.ActorId!.Value, http.Headers["Idempotency-Key"], body, ct);
                return created ? Results.Created($"/api/payments/{payment.Id}", payment) : Results.Ok(payment);
            })).WithSummary("AGENT only. Pays a bill on behalf of a customer (debits customer wallet, credits 40% commission to agent on completion).");

        api.MapGet("/agent/payments", async (int? limit, HttpRequest http, ActorService actors, PaymentService payments, CancellationToken ct) =>
        {
            var actor = await actors.RequireRoleAsync(http, ActorService.Agent, ct);
            if (actor.Error is not null) return actor.Error;
            return Results.Ok(await payments.ListAgentPaymentsAsync(actor.ActorId!.Value, limit ?? 50, ct));
        }).WithSummary("AGENT only. Lists payments made by this agent and commissions earned.");

        api.MapGet("/agent/customers", async (string? search, int? limit, HttpRequest http, ActorService actors, VerificationService verification, CancellationToken ct) =>
        {
            var actor = await actors.RequireRoleAsync(http, ActorService.Agent, ct);
            if (actor.Error is not null) return actor.Error;
            var all = await verification.SearchCustomersAsync(search, limit ?? 30, ct);
            return Results.Ok(all.Where(c => c.Status == "ACTIVE").ToList());
        }).WithSummary("AGENT only. Search active customers to assist with cash top-ups or bill payments.");

        api.MapPost("/callbacks/topupnet", async (TopUpNetCallback body, HttpRequest http, TopUpNetAdapter adapter, PaymentService payments, CancellationToken ct) =>
        {
            if (!adapter.IsAuthentic(http.Headers["X-Callback-Token"])) return Results.Unauthorized();
            if (TopUpNetAdapter.ReadResult(body) is not { } result) return Results.BadRequest(new { error = "Status must be success or failed." });
            var payment = await payments.FindByReferenceAsync(body.Reference, adapter.Key, ct);
            if (payment is null) return Results.NotFound(new { error = "Payment was not found." });
            await payments.ApplyResultAsync(payment.Id, result, "topupnet-callback", CancellationToken.None);
            return Results.Ok();
        });

        api.MapGet("/support/payments/{reference}", async (string reference, HttpRequest http, ActorService actors, PaymentService payments, CancellationToken ct) =>
        {
            var actor = await actors.RequireRoleAsync(http, "SUPPORT", ct);
            if (actor.Error is not null) return actor.Error;
            var detail = await payments.GetHistoryAsync(reference, ct);
            return detail is null ? Results.NotFound(new { error = "Payment was not found." }) : Results.Ok(detail);
        });

        api.MapPost("/support/accounts/{userId:guid}/block", (Guid userId, HttpRequest http, ActorService actors, NpgsqlDataSource db, CancellationToken ct) =>
            SetBlockAsync(userId, DateTimeOffset.UtcNow.AddYears(100), http, actors, db, ct));
        api.MapPost("/support/accounts/{userId:guid}/unblock", (Guid userId, HttpRequest http, ActorService actors, NpgsqlDataSource db, CancellationToken ct) =>
            SetBlockAsync(userId, null, http, actors, db, ct));
    }

    private static async Task<IResult> SetBlockAsync(Guid userId, DateTimeOffset? until, HttpRequest http, ActorService actors, NpgsqlDataSource db, CancellationToken ct)
    {
        var actor = await actors.RequireRoleAsync(http, "SUPPORT", ct);
        if (actor.Error is not null) return actor.Error;

        await using var connection = await db.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        if (await WalletLedger.LockWalletAsync(connection, transaction, userId, ct) is null)
            return Results.NotFound(new { error = "Account was not found." });
        await WalletLedger.SetBlockedUntilAsync(connection, transaction, userId, until, ct);
        if (until is null) await WalletLedger.ResetVelocityWindowAsync(connection, transaction, userId, ct);
        await AuditWriter.WriteAsync(connection, transaction, actor.ActorId.ToString()!,
            until is null ? "ACCOUNT_UNBLOCKED" : "ACCOUNT_BLOCKED", "User", userId, "support action", ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RunAsync(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (PaymentRequestException e) { return Results.Json(new { error = e.Message }, statusCode: e.StatusCode); }
    }
}
