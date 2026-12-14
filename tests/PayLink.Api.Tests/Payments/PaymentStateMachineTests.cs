using PayLink.Api.Payments;

namespace PayLink.Api.Tests.Payments;

// TDD #1 (RED step): these tests describe brief section 2.5 before any implementation exists.
public class PaymentStateMachineTests
{
    // Independent copy of the brief's table (section 2.5). If the implementation allows
    // anything outside this list, the exhaustive test below fails.
    private static readonly (PaymentStatus From, PaymentTrigger Trigger, PaymentStatus To)[] Allowed =
    [
        (PaymentStatus.Initiated, PaymentTrigger.FundsHeld, PaymentStatus.FundsHeld),
        (PaymentStatus.Initiated, PaymentTrigger.RejectedByFraudOrFunds, PaymentStatus.Rejected),
        (PaymentStatus.FundsHeld, PaymentTrigger.SentToBiller, PaymentStatus.SentToBiller),
        (PaymentStatus.SentToBiller, PaymentTrigger.BillerConfirmed, PaymentStatus.Completed),
        (PaymentStatus.SentToBiller, PaymentTrigger.BillerRefused, PaymentStatus.Failed),
        (PaymentStatus.SentToBiller, PaymentTrigger.BillerTimedOut, PaymentStatus.Unknown),
        (PaymentStatus.Unknown, PaymentTrigger.BillerLaterConfirmed, PaymentStatus.Completed),
        (PaymentStatus.Unknown, PaymentTrigger.BillerLaterRefused, PaymentStatus.Failed),
        (PaymentStatus.Failed, PaymentTrigger.HoldReleased, PaymentStatus.Refunded),
    ];

    public static IEnumerable<object[]> AllowedTransitions() =>
        Allowed.Select(t => new object[] { t.From, t.Trigger, t.To });

    public static IEnumerable<object[]> IllegalTransitions()
    {
        foreach (var from in Enum.GetValues<PaymentStatus>())
            foreach (var trigger in Enum.GetValues<PaymentTrigger>())
                if (!Allowed.Any(a => a.From == from && a.Trigger == trigger))
                    yield return new object[] { from, trigger };
    }

    [Fact]
    public void NewPayment_StartsInInitiated()
    {
        var payment = new Payment(Guid.NewGuid());

        Assert.Equal(PaymentStatus.Initiated, payment.Status);
        Assert.Empty(payment.History);
    }

    [Theory]
    [MemberData(nameof(AllowedTransitions))]
    public void Apply_AllowedTransition_MovesToExpectedState(PaymentStatus from, PaymentTrigger trigger, PaymentStatus to)
    {
        var payment = Payment.Rehydrate(Guid.NewGuid(), from);

        var transition = payment.Apply(trigger, DateTimeOffset.UnixEpoch);

        Assert.Equal(to, payment.Status);
        Assert.Equal(from, transition.From);
        Assert.Equal(to, transition.To);
        Assert.Equal(trigger, transition.Trigger);
    }

    [Theory]
    [MemberData(nameof(IllegalTransitions))]
    public void Apply_IllegalTransition_IsRejectedAndStateIsUnchanged(PaymentStatus from, PaymentTrigger trigger)
    {
        var payment = Payment.Rehydrate(Guid.NewGuid(), from);

        var error = Assert.Throws<InvalidTransitionException>(() => payment.Apply(trigger, DateTimeOffset.UnixEpoch));

        Assert.Equal(from, error.From);
        Assert.Equal(trigger, error.Trigger);
        Assert.Equal(from, payment.Status);
        Assert.Empty(payment.History);
    }

    [Theory]
    [InlineData(PaymentStatus.Completed)]
    [InlineData(PaymentStatus.Rejected)]
    [InlineData(PaymentStatus.Refunded)]
    public void FinalStates_AreFinal_AndAcceptNoTrigger(PaymentStatus status)
    {
        Assert.True(PaymentState.For(status).IsFinal);
        foreach (var trigger in Enum.GetValues<PaymentTrigger>())
            Assert.Throws<InvalidTransitionException>(() => PaymentState.For(status).Handle(trigger));
    }

    [Theory]
    [InlineData(PaymentStatus.Initiated)]
    [InlineData(PaymentStatus.FundsHeld)]
    [InlineData(PaymentStatus.SentToBiller)]
    [InlineData(PaymentStatus.Failed)]
    [InlineData(PaymentStatus.Unknown)]
    public void NonFinalStates_AreNotFinal(PaymentStatus status) =>
        Assert.False(PaymentState.For(status).IsFinal);

    [Fact]
    public void Unknown_IsNeverRefundedDirectly()
    {
        // Brief 2.5: money only returns once the system is sure the biller did not get the payment,
        // so Unknown must first become Failed and only then Refunded.
        var payment = Payment.Rehydrate(Guid.NewGuid(), PaymentStatus.Unknown);

        Assert.Throws<InvalidTransitionException>(() => payment.Apply(PaymentTrigger.HoldReleased, DateTimeOffset.UnixEpoch));
        Assert.Equal(PaymentStatus.Unknown, payment.Status);
    }

    [Fact]
    public void LateSuccessAfterFailure_DoesNotCompleteThePayment()
    {
        var payment = Payment.Rehydrate(Guid.NewGuid(), PaymentStatus.Failed);

        Assert.Throws<InvalidTransitionException>(() => payment.Apply(PaymentTrigger.BillerLaterConfirmed, DateTimeOffset.UnixEpoch));
        Assert.Throws<InvalidTransitionException>(() => payment.Apply(PaymentTrigger.BillerConfirmed, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void SecondConfirmation_OfACompletedPayment_IsRejected()
    {
        // Hard case 6: duplicate callback must not complete twice.
        var payment = Payment.Rehydrate(Guid.NewGuid(), PaymentStatus.Completed);

        Assert.Throws<InvalidTransitionException>(() => payment.Apply(PaymentTrigger.BillerConfirmed, DateTimeOffset.UnixEpoch));
        Assert.Throws<InvalidTransitionException>(() => payment.Apply(PaymentTrigger.BillerLaterConfirmed, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void HappyPath_RecordsEveryTransitionInOrder()
    {
        var payment = new Payment(Guid.NewGuid());
        var at = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

        payment.Apply(PaymentTrigger.FundsHeld, at);
        payment.Apply(PaymentTrigger.SentToBiller, at.AddSeconds(1));
        payment.Apply(PaymentTrigger.BillerConfirmed, at.AddSeconds(2), "ElectroCo ref 42");

        Assert.Equal(PaymentStatus.Completed, payment.Status);
        Assert.Equal(
            new[] { PaymentStatus.FundsHeld, PaymentStatus.SentToBiller, PaymentStatus.Completed },
            payment.History.Select(h => h.To).ToArray());
        Assert.Equal("ElectroCo ref 42", payment.History[^1].Detail);
        Assert.Equal(at.AddSeconds(2), payment.History[^1].At);
    }

    [Fact]
    public void TimeoutPath_ThenLateRefusal_ThenRefund()
    {
        // Hard cases 2 and 3 combined: Initiated -> ... -> Unknown -> Failed -> Refunded.
        var payment = new Payment(Guid.NewGuid());

        payment.Apply(PaymentTrigger.FundsHeld, DateTimeOffset.UnixEpoch);
        payment.Apply(PaymentTrigger.SentToBiller, DateTimeOffset.UnixEpoch);
        payment.Apply(PaymentTrigger.BillerTimedOut, DateTimeOffset.UnixEpoch);
        payment.Apply(PaymentTrigger.BillerLaterRefused, DateTimeOffset.UnixEpoch);
        payment.Apply(PaymentTrigger.HoldReleased, DateTimeOffset.UnixEpoch);

        Assert.Equal(PaymentStatus.Refunded, payment.Status);
        Assert.Equal(5, payment.History.Count);
    }

    [Fact]
    public void For_ReturnsAStateForEveryStatus()
    {
        foreach (var status in Enum.GetValues<PaymentStatus>())
            Assert.Equal(status, PaymentState.For(status).Status);
    }
}
