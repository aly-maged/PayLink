namespace PayLink.Api.Payments;

public sealed class InvalidTransitionException(PaymentStatus from, PaymentTrigger trigger)
    : InvalidOperationException($"Payment in state {from} cannot handle {trigger}.")
{
    public PaymentStatus From { get; } = from;
    public PaymentTrigger Trigger { get; } = trigger;
}
