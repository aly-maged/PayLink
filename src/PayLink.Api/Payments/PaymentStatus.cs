namespace PayLink.Api.Payments;

/// <summary>The eight payment states of brief section 2.5. Persisted as upper snake case (see <see cref="PaymentStatusNames"/>).</summary>
public enum PaymentStatus
{
    Initiated,
    FundsHeld,
    SentToBiller,
    Completed,
    Rejected,
    Failed,
    Unknown,
    Refunded,
}

/// <summary>Events that can move a payment between states. One trigger per row of the brief's transition table.</summary>
public enum PaymentTrigger
{
    /// <summary>Fraud checks passed and the wallet has enough funds (hold placed).</summary>
    FundsHeld,
    /// <summary>A fraud check failed or funds are insufficient.</summary>
    RejectedByFraudOrFunds,
    /// <summary>The request was sent to the biller.</summary>
    SentToBiller,
    /// <summary>The biller confirmed the payment.</summary>
    BillerConfirmed,
    /// <summary>The biller refused the payment.</summary>
    BillerRefused,
    /// <summary>No answer from the biller within the timeout.</summary>
    BillerTimedOut,
    /// <summary>An Unknown payment was later confirmed (callback, re-query or settlement file).</summary>
    BillerLaterConfirmed,
    /// <summary>An Unknown payment was later refused, or reconciliation found no payment at the biller.</summary>
    BillerLaterRefused,
    /// <summary>The hold of a Failed payment was released back to the wallet.</summary>
    HoldReleased,
}

public static class PaymentStatusNames
{
    /// <summary>Database representation, e.g. <c>SENT_TO_BILLER</c>; matches the CHECK constraint in migration 002.</summary>
    public static string ToDb(this PaymentStatus status) => status switch
    {
        PaymentStatus.Initiated => "INITIATED",
        PaymentStatus.FundsHeld => "FUNDS_HELD",
        PaymentStatus.SentToBiller => "SENT_TO_BILLER",
        PaymentStatus.Completed => "COMPLETED",
        PaymentStatus.Rejected => "REJECTED",
        PaymentStatus.Failed => "FAILED",
        PaymentStatus.Unknown => "UNKNOWN",
        PaymentStatus.Refunded => "REFUNDED",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static PaymentStatus FromDb(string value) => value switch
    {
        "INITIATED" => PaymentStatus.Initiated,
        "FUNDS_HELD" => PaymentStatus.FundsHeld,
        "SENT_TO_BILLER" => PaymentStatus.SentToBiller,
        "COMPLETED" => PaymentStatus.Completed,
        "REJECTED" => PaymentStatus.Rejected,
        "FAILED" => PaymentStatus.Failed,
        "UNKNOWN" => PaymentStatus.Unknown,
        "REFUNDED" => PaymentStatus.Refunded,
        _ => throw new ArgumentException($"Unknown payment status '{value}'.", nameof(value)),
    };
}
