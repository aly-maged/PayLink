using Microsoft.AspNetCore.Mvc;

namespace PayLink.Api.Payments;

public static class PaymentEndpoints
{
    public static void MapPaymentEndpoints(this WebApplication app)
    {
        var payments = app.MapGroup("/api/payments").WithTags("Payments");

        payments.MapPost("", async (PayRequest request, [FromHeader(Name = "Idempotency-Key")] string? key,
            PaymentService service, HttpResponse response, CancellationToken cancellationToken) =>
        {
            try
            {
                var result = await service.PayAsync(request, key, cancellationToken);
                if (result.Replayed) response.Headers["Idempotent-Replay"] = "true";
                return Results.Created($"/api/payments/{result.Payment.PaymentId}", result.Payment);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
            catch (KeyNotFoundException exception)
            {
                return Results.NotFound(new { error = exception.Message });
            }
            catch (IdempotencyConflictException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });

        payments.MapGet("/{paymentId:guid}", async (Guid paymentId, PaymentService service, CancellationToken cancellationToken) =>
            await service.GetAsync(paymentId, cancellationToken) is { } payment
                ? Results.Ok(payment)
                : Results.NotFound(new { error = "Payment was not found." }));
    }
}
