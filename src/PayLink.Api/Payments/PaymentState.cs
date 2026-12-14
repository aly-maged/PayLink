namespace PayLink.Api.Payments;

public enum PaymentStatus { Initiated, FundsHeld, SentToBiller, Completed, Failed, Unknown, Rejected, Refunded }

public enum PaymentEvent { ChecksPassed, ChecksFailed, SentToBiller, BillerConfirmed, BillerRefused, TimedOut, HoldReleased }

public sealed class InvalidTransitionException(PaymentStatus from, PaymentEvent trigger)
    : InvalidOperationException($"A {from} payment cannot handle {trigger}.");

/// <summary>State pattern: each state lists only the events it accepts (brief section 2.5).</summary>
public abstract class PaymentState
{
    public static PaymentState For(PaymentStatus status) => status switch
    {
        PaymentStatus.Initiated => new InitiatedState(),
        PaymentStatus.FundsHeld => new FundsHeldState(),
        PaymentStatus.SentToBiller => new SentToBillerState(),
        PaymentStatus.Unknown => new UnknownState(),
        PaymentStatus.Failed => new FailedState(),
        PaymentStatus.Completed => new FinalState(PaymentStatus.Completed),
        PaymentStatus.Rejected => new FinalState(PaymentStatus.Rejected),
        PaymentStatus.Refunded => new FinalState(PaymentStatus.Refunded),
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    protected abstract PaymentStatus Status { get; }

    public virtual PaymentStatus On(PaymentEvent trigger) => throw new InvalidTransitionException(Status, trigger);
}

public sealed class InitiatedState : PaymentState
{
    protected override PaymentStatus Status => PaymentStatus.Initiated;

    public override PaymentStatus On(PaymentEvent trigger) => trigger switch
    {
        PaymentEvent.ChecksPassed => PaymentStatus.FundsHeld,
        PaymentEvent.ChecksFailed => PaymentStatus.Rejected,
        _ => base.On(trigger),
    };
}

public sealed class FundsHeldState : PaymentState
{
    protected override PaymentStatus Status => PaymentStatus.FundsHeld;

    public override PaymentStatus On(PaymentEvent trigger) =>
        trigger == PaymentEvent.SentToBiller ? PaymentStatus.SentToBiller : base.On(trigger);
}

public sealed class SentToBillerState : PaymentState
{
    protected override PaymentStatus Status => PaymentStatus.SentToBiller;

    public override PaymentStatus On(PaymentEvent trigger) => trigger switch
    {
        PaymentEvent.BillerConfirmed => PaymentStatus.Completed,
        PaymentEvent.BillerRefused => PaymentStatus.Failed,
        PaymentEvent.TimedOut => PaymentStatus.Unknown,
        _ => base.On(trigger),
    };
}

public sealed class UnknownState : PaymentState
{
    protected override PaymentStatus Status => PaymentStatus.Unknown;

    public override PaymentStatus On(PaymentEvent trigger) => trigger switch
    {
        PaymentEvent.BillerConfirmed => PaymentStatus.Completed,
        PaymentEvent.BillerRefused => PaymentStatus.Failed,
        _ => base.On(trigger),
    };
}

public sealed class FailedState : PaymentState
{
    protected override PaymentStatus Status => PaymentStatus.Failed;

    public override PaymentStatus On(PaymentEvent trigger) =>
        trigger == PaymentEvent.HoldReleased ? PaymentStatus.Refunded : base.On(trigger);
}

public sealed class FinalState(PaymentStatus status) : PaymentState
{
    protected override PaymentStatus Status => status;
}
