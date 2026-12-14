namespace PayLink.Api.Payments;

/// <summary>One recorded move between states. Persisted later as a row of <c>payment_events</c>.</summary>
public sealed record PaymentTransition(
    PaymentStatus From,
    PaymentStatus To,
    PaymentTrigger Trigger,
    DateTimeOffset At,
    string? Detail);

/// <summary>
/// Payment aggregate (domain only, no database access). All status changes go through <see cref="Apply"/>,
/// which delegates to the current <see cref="PaymentState"/>.
/// </summary>
public sealed class Payment
{
    private readonly List<PaymentTransition> _history = [];
    private PaymentState _state;

    public Payment(Guid id) : this(id, PaymentStatus.Initiated) { }

    private Payment(Guid id, PaymentStatus status)
    {
        Id = id;
        _state = PaymentState.For(status);
    }

    public Guid Id { get; }
    public PaymentStatus Status => _state.Status;
    public bool IsFinal => _state.IsFinal;

    /// <summary>Transitions applied since this object was created or rehydrated.</summary>
    public IReadOnlyList<PaymentTransition> History => _history;

    /// <summary>Rebuilds a payment loaded from the database in its stored status, with an empty history.</summary>
    public static Payment Rehydrate(Guid id, PaymentStatus status) => new(id, status);

    /// <summary>Applies a trigger. Throws <see cref="InvalidTransitionException"/> (state unchanged) if not allowed.</summary>
    public PaymentTransition Apply(PaymentTrigger trigger, DateTimeOffset at, string? detail = null)
    {
        var next = _state.Handle(trigger);
        var transition = new PaymentTransition(_state.Status, next.Status, trigger, at, detail);
        _state = next;
        _history.Add(transition);
        return transition;
    }
}
