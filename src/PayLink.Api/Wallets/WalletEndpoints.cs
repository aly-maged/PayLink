using PayLink.Api.Security;

namespace PayLink.Api.Wallets;

public static class WalletEndpoints
{
    public static void MapWalletEndpoints(this WebApplication app)
    {
        var me = app.MapGroup("/api/me").WithTags("Wallets");
        me.MapGet("/wallet", (HttpRequest http, ActorService actors, WalletService service, CancellationToken ct) =>
            Async(http, actors, ct, [ActorService.Customer, ActorService.Agent], async (actor, _) =>
            {
                var walletId = await service.GetWalletIdForUserAsync(actor, ct);
                return walletId is null ? Results.NotFound(new { error = "Wallet was not found." }) : Results.Ok(await service.GetBalanceAsync(walletId.Value, ct));
            })).WithSummary("CUSTOMER or AGENT. Own wallet: available and held balance.");

        var wallets = app.MapGroup("/api/wallets").WithTags("Wallets");

        wallets.MapGet("/{walletId:guid}", (Guid walletId, HttpRequest http, ActorService actors, WalletService service, CancellationToken ct) =>
            AsyncOwned(http, actors, service, walletId, ct, async () =>
            {
                var result = await service.GetBalanceAsync(walletId, ct);
                return result is null ? Results.NotFound(new { error = "Wallet was not found." }) : Results.Ok(result);
            })).WithSummary("Wallet owner, SUPPORT or ADMIN. Anyone else gets 404 so wallet ids cannot be probed.");

        wallets.MapGet("/{walletId:guid}/ledger", (Guid walletId, HttpRequest http, ActorService actors, WalletService service, CancellationToken ct) =>
            AsyncOwned(http, actors, service, walletId, ct, async () =>
            {
                var result = await service.GetLedgerAsync(walletId, ct);
                return result is null ? Results.NotFound(new { error = "Wallet was not found." }) : Results.Ok(result);
            })).WithSummary("Wallet owner, SUPPORT or ADMIN. Transaction (ledger) history, newest first.");

        wallets.MapPost("/{walletId:guid}/top-ups", (Guid walletId, TopUpRequest? body, HttpRequest http, ActorService actors, WalletService service, CancellationToken ct) =>
            Async(http, actors, ct, [ActorService.Customer, ActorService.Agent], async (actor, role) =>
            {
                // A customer may only add money to their own wallet with the simulated card; only an agent takes cash,
                // and the agent id is always the authenticated agent, never a value from the request body.
                if (body is null) return Results.BadRequest(new { error = "A JSON request body is required." });
                TopUpRequest safe;
                if (role == ActorService.Customer)
                {
                    if (body.Method != "SIMULATED_CARD") return Results.Json(new { error = "Customers can top up with SIMULATED_CARD only; cash is taken by an agent." }, statusCode: 403);
                    if (await service.GetOwnerAsync(walletId, ct) != actor) return Results.NotFound(new { error = "Wallet was not found." });
                    safe = body with { AgentId = null };
                }
                else
                {
                    if (body.Method != "AGENT_CASH") return Results.Json(new { error = "Agents record AGENT_CASH top-ups." }, statusCode: 403);
                    safe = body with { AgentId = actor };
                }
                try { return Results.Ok(await service.TopUpAsync(walletId, safe, ct)); }
                catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
                catch (KeyNotFoundException e) { return Results.NotFound(new { error = e.Message }); }
            })).WithSummary("CUSTOMER (own wallet, SIMULATED_CARD) or AGENT (AGENT_CASH). Writes a TOP_UP ledger entry and an audit record.");
    }

    private static async Task<IResult> Async(HttpRequest http, ActorService actors, CancellationToken ct, string[] roles, Func<Guid, string, Task<IResult>> action)
    {
        var actor = await actors.RequireAnyRoleAsync(http, ct, roles);
        return actor.Error ?? await action(actor.ActorId!.Value, actor.Role!);
    }

    private static async Task<IResult> AsyncOwned(HttpRequest http, ActorService actors, WalletService wallets, Guid walletId, CancellationToken ct, Func<Task<IResult>> action)
    {
        var actor = await actors.RequireAnyRoleAsync(http, ct, ActorService.Customer, ActorService.Agent, ActorService.Support, ActorService.Admin);
        if (actor.Error is not null) return actor.Error;
        var staff = actor.Role is ActorService.Support or ActorService.Admin;
        if (!staff && await wallets.GetOwnerAsync(walletId, ct) != actor.ActorId) return Results.NotFound(new { error = "Wallet was not found." });
        return await action();
    }
}
