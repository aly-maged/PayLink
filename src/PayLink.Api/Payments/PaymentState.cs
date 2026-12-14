namespace PayLink.Api.Payments;

/// <summary>
/// STATE pattern: one class per node of the payment state diagram. Each state knows which triggers it accepts
/// and which state follows; everything else is rejected, so illegal transitions cannot be written by accident.
/// States hold no data, so a single shared instance per state is safe.
/// </summary>
public abstract class PaymentState
{
    public abstract PaymentStatus Status { get; }

    /// <summary>Completed, Rejected and Refunded accept nothing (brief 2.5).</summary>
    public virtual bool IsFinal => false;

    /// <summary>Returns the next state, or throws <see cref="InvalidTransitionException"/>.</summary>
    public PaymentState Handle(PaymentTrigger trigger) =>
        Next(trigger) ?? throw new InvalidTransitionException(Status, trigger);

    protected abstract PaymentState? Next(PaymentTrigger trigger);

    public static PaymentState For(PaymentStatus status) => status switch
    {
        PaymentStatus.Initiated => InitiatedState.Instance,
        PaymentStatus.FundsHeld => FundsHeldState.Instance,
        PaymentStatus.SentToBiller => SentToBillerState.Instance,
        PaymentStatus.Completed => CompletedState.Instance,
        PaymentStatus.Rejected => RejectedState.Instance,
        PaymentStatus.Failed => FailedState.Instance,
        PaymentStatus.Unknown => UnknownState.Instance,
        PaymentStatus.Refunded => RefundedState.Instance,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };
}

public sealed class InitiatedState : PaymentState
{
    public static readonly InitiatedState Instance = new();
    public override PaymentStatus Status => PaymentStatus.Initiated;

    protected override PaymentState? Next(PaymentTrigger trigger) => trigger switch
    {
        PaymentTrigger.FundsHeld => FundsHeldState.Instance,
        PaymentTrigger.RejectedByFraudOrFunds => RejectedState.Instance,
        _ => null,
    };
}

public sealed class FundsHeldState : PaymentState
{
    public static readonly FundsHeldState Instance = new();
    public override PaymentStatus Status => PaymentStatus.FundsHeld;

    protected override PaymentState? Next(PaymentTrigger trigger) => trigger switch
    {
        PaymentTrigger.SentToBiller => SentToBillerState.Instance,
        _ => null,
    };
}

public sealed class SentToBillerState : PaymentState
{
    public static readonly SentToBillerState Instance = new();
    public override PaymentStatus Status => PaymentStatus.SentToBiller;

    protected override PaymentState? Next(PaymentTrigger trigger) => trigger switch
    {
        PaymentTrigger.BillerConfirmed => CompletedState.Instance,
        PaymentTrigger.BillerRefused => FailedState.Instance,
        PaymentTrigger.BillerTimedOut => UnknownState.Instance,
        _ => null,
    };
}

public sealed class UnknownState : PaymentState
{
    public static readonly UnknownState Instance = new();
    public override PaymentStatus Status => PaymentStatus.Unknown;

    // Deliberately no HoldReleased: Unknown is never refunded directly, it must become Failed first.
    protected override PaymentState? Next(PaymentTrigger trigger) => trigger switch
    {
        PaymentTrigger.BillerLaterConfirmed => CompletedState.Instance,
        PaymentTrigger.BillerLaterRefused => FailedState.Instance,
        _ => null,
    };
}

public sealed class FailedState : PaymentState
{
    public static readonly FailedState Instance = new();
    public override PaymentStatus Status => PaymentStatus.Failed;

    protected override PaymentState? Next(PaymentTrigger trigger) => trigger switch
    {
        PaymentTrigger.HoldReleased => RefundedState.Instance,
        _ => null,
    };
}

public sealed class CompletedState : PaymentState
{
    public static readonly CompletedState Instance = new();
    public override PaymentStatus Status => PaymentStatus.Completed;
    public override bool IsFinal => true;
    protected override PaymentState? Next(PaymentTrigger trigger) => null;
}

public sealed class RejectedState : PaymentState
{
    public static readonly RejectedState Instance = new();
    public override PaymentStatus Status => PaymentStatus.Rejected;
    public override bool IsFinal => true;
    protected override PaymentState? Next(PaymentTrigger trigger) => null;
}

public sealed class RefundedState : PaymentState
{
    public static readonly RefundedState Instance = new();
    public override PaymentStatus Status => PaymentStatus.Refunded;
    public override bool IsFinal => true;
    protected override PaymentState? Next(PaymentTrigger trigger) => null;
}
