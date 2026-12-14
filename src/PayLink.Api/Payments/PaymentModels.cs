namespace PayLink.Api.Payments;

public sealed record PayRequest(Guid CustomerId, Guid ServiceId, decimal Amount, Guid? AgentId, Dictionary<string, string>? Inputs);

public sealed record PaymentResponse(Guid PaymentId, string Reference, string Status, decimal Amount, decimal Fee, decimal Total, string? Reason);

public sealed record PayResult(PaymentResponse Payment, bool Replayed);

public sealed class IdempotencyConflictException()
    : InvalidOperationException("This idempotency key was already used for a different request.");

public static class PaymentStatusCodes
{
    public static string ToCode(this PaymentStatus status) => status switch
    {
        PaymentStatus.Initiated => "INITIATED",
        PaymentStatus.FundsHeld => "FUNDS_HELD",
        PaymentStatus.SentToBiller => "SENT_TO_BILLER",
        PaymentStatus.Completed => "COMPLETED",
        PaymentStatus.Failed => "FAILED",
        PaymentStatus.Unknown => "UNKNOWN",
        PaymentStatus.Rejected => "REJECTED",
        PaymentStatus.Refunded => "REFUNDED",
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };
}
