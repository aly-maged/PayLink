using PayLink.Api.Security;

namespace PayLink.Api.Security;

public static class AuthEndpoints
{
    public const string RateLimitPolicy = "auth";

    public static void MapAuthEndpoints(this WebApplication app)
    {
        // ----- public: register and login (rate limited per client IP) -----
        var auth = app.MapGroup("/api/auth").WithTags("Authentication");

        auth.MapPost("/register", (RegisterRequest body, AuthService service, CancellationToken ct) =>
            Run(async () => Results.Created("/api/auth/me", await service.RegisterAsync(body, ct))))
            .RequireRateLimiting(RateLimitPolicy)
            .WithSummary("Customer self-registration (public). Always creates a CUSTOMER with BASIC verification; the request cannot choose a role.");

        auth.MapPost("/login", (LoginRequest body, AuthService service, CancellationToken ct) =>
            Run(async () => Results.Ok(await service.LoginAsync(body, ct))))
            .RequireRateLimiting(RateLimitPolicy)
            .WithSummary("Email + password login (public). Returns a bearer token. 5 consecutive failures lock the account for 15 minutes.");

        // ----- any signed-in user -----
        auth.MapPost("/logout", (HttpRequest http, ActorService actors, AuthService service, CancellationToken ct) =>
            Run(async () =>
            {
                var actor = await actors.AuthenticateAsync(http, allowPasswordChange: true, ct);
                if (actor.Error is not null) return actor.Error;
                await service.LogoutAsync(actor.ActorId!.Value, ct);
                return Results.NoContent();
            })).WithSummary("Signed-in users. Invalidates every token issued so far to this user.");

        auth.MapGet("/me", (HttpRequest http, ActorService actors, AuthService service, CancellationToken ct) =>
            Run(async () =>
            {
                var actor = await actors.AuthenticateAsync(http, allowPasswordChange: true, ct);
                if (actor.Error is not null) return actor.Error;
                return Results.Ok(await service.GetProfileAsync(actor.ActorId!.Value, ct));
            })).WithSummary("Signed-in users. Own profile, verification level (customers) and wallet id. Never includes a password hash.");

        auth.MapPost("/change-password", (ChangePasswordRequest body, HttpRequest http, ActorService actors, AuthService service, CancellationToken ct) =>
            Run(async () =>
            {
                var actor = await actors.AuthenticateAsync(http, allowPasswordChange: true, ct);
                if (actor.Error is not null) return actor.Error;
                return Results.Ok(await service.ChangePasswordAsync(actor.ActorId!.Value, body, ct));
            })).WithSummary("Signed-in users. Required at first login for staff created with a temporary password. Returns a fresh token.");

        // ----- admin: staff management -----
        var staff = app.MapGroup("/api/admin/staff").WithTags("Staff management (admin)");

        staff.MapGet("", (HttpRequest http, ActorService actors, AuthService service, CancellationToken ct) =>
            AsRole(http, actors, ct, [ActorService.Admin], async _ => Results.Ok(await service.ListStaffAsync(ct))))
            .WithSummary("ADMIN. Lists Admin, Support and Agent accounts.");

        staff.MapPost("", (CreateStaffRequest body, HttpRequest http, ActorService actors, AuthService service, CancellationToken ct) =>
            AsRole(http, actors, ct, [ActorService.Admin], async actor =>
            {
                var created = await service.CreateStaffAsync(actor, body, ct);
                return Results.Created($"/api/admin/staff/{created.Staff.Id}", created);
            })).WithSummary("ADMIN only. Creates an Admin, Support or Agent. If no initialPassword is given a temporary one is returned once. The new user must change it at first login.");

        staff.MapPut("/{staffId:guid}", (Guid staffId, UpdateStaffRequest body, HttpRequest http, ActorService actors, AuthService service, CancellationToken ct) =>
            AsRole(http, actors, ct, [ActorService.Admin], async actor => Results.Ok(await service.UpdateStaffAsync(actor, staffId, body, ct))))
            .WithSummary("ADMIN only. Edit name, role or ACTIVE/DISABLED status. The last active administrator cannot be disabled or demoted.");

        // ----- customers and verification -----
        var admin = app.MapGroup("/api/admin").WithTags("Customers and verification (admin)");

        admin.MapGet("/customers", (string? search, int? limit, HttpRequest http, ActorService actors, VerificationService service, CancellationToken ct) =>
            AsRole(http, actors, ct, [ActorService.Admin, ActorService.Support], async _ => Results.Ok(await service.SearchCustomersAsync(search, limit ?? 50, ct))))
            .WithSummary("ADMIN or SUPPORT. Search customers by email, name or phone.");

        admin.MapGet("/customers/{customerId:guid}", (Guid customerId, HttpRequest http, ActorService actors, VerificationService service, CancellationToken ct) =>
            AsRole(http, actors, ct, [ActorService.Admin, ActorService.Support], async _ =>
                await service.GetCustomerAsync(customerId, ct) is { } c ? Results.Ok(c) : Results.NotFound(new { error = "Customer was not found." })))
            .WithSummary("ADMIN or SUPPORT. One customer's account information.");

        admin.MapPut("/customers/{customerId:guid}/verification", (Guid customerId, SetVerificationRequest body, HttpRequest http, ActorService actors, VerificationService service, CancellationToken ct) =>
            AsRole(http, actors, ct, [ActorService.Admin], async actor =>
            {
                await service.SetLevelAsync(actor, customerId, body, ct);
                return Results.NoContent();
            })).WithSummary("ADMIN only. Set BASIC or VERIFIED (reason required, audited). Basic daily limit 5,000 EGP; Verified 30,000 EGP.");

        admin.MapGet("/verification-requests", (string? status, HttpRequest http, ActorService actors, VerificationService service, CancellationToken ct) =>
            AsRole(http, actors, ct, [ActorService.Admin], async _ => Results.Ok(await service.ListAsync(status ?? "PENDING", null, ct))))
            .WithSummary("ADMIN only. Verification requests (default PENDING).");

        admin.MapPost("/verification-requests/{requestId:guid}/approve", (Guid requestId, VerificationDecisionRequest body, HttpRequest http, ActorService actors, VerificationService service, CancellationToken ct) =>
            AsRole(http, actors, ct, [ActorService.Admin], async actor =>
            {
                await service.DecideAsync(actor, requestId, approve: true, body.Reason, ct);
                return Results.NoContent();
            })).WithSummary("ADMIN only. Approves a request and upgrades the customer to VERIFIED.");

        admin.MapPost("/verification-requests/{requestId:guid}/reject", (Guid requestId, VerificationDecisionRequest body, HttpRequest http, ActorService actors, VerificationService service, CancellationToken ct) =>
            AsRole(http, actors, ct, [ActorService.Admin], async actor =>
            {
                await service.DecideAsync(actor, requestId, approve: false, body.Reason, ct);
                return Results.NoContent();
            })).WithSummary("ADMIN only. Rejects a request; the level stays BASIC.");

        var me = app.MapGroup("/api/me").WithTags("Customer self-service");

        me.MapPost("/verification-requests", (VerificationNoteRequest body, HttpRequest http, ActorService actors, VerificationService service, CancellationToken ct) =>
            AsRole(http, actors, ct, [ActorService.Customer], async actor => Results.Created("/api/me/verification-requests", await service.RequestAsync(actor, body.Note, ct))))
            .WithSummary("CUSTOMER. Asks for an upgrade to Verified. Does not change the level; an admin decides.");

        me.MapGet("/verification-requests", (HttpRequest http, ActorService actors, VerificationService service, CancellationToken ct) =>
            AsRole(http, actors, ct, [ActorService.Customer], async actor => Results.Ok(await service.ListAsync(null, actor, ct))))
            .WithSummary("CUSTOMER. Own verification requests and their outcome.");
    }

    private static async Task<IResult> AsRole(HttpRequest http, ActorService actors, CancellationToken ct, string[] roles, Func<Guid, Task<IResult>> action)
    {
        var actor = await actors.RequireAnyRoleAsync(http, ct, roles);
        if (actor.Error is not null) return actor.Error;
        return await Run(() => action(actor.ActorId!.Value));
    }

    internal static async Task<IResult> Run(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (AuthException e) { return Results.Json(new { error = e.Message }, statusCode: e.StatusCode); }
    }
}
