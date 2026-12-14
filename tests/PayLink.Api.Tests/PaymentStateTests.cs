using PayLink.Api.Payments;

namespace PayLink.Api.Tests;

public class PaymentStateTests
{
    [Theory]
    [InlineData(PaymentStatus.Initiated, PaymentEvent.ChecksPassed, PaymentStatus.FundsHeld)]
    [InlineData(PaymentStatus.Initiated, PaymentEvent.ChecksFailed, PaymentStatus.Rejected)]
    [InlineData(PaymentStatus.FundsHeld, PaymentEvent.SentToBiller, PaymentStatus.SentToBiller)]
    [InlineData(PaymentStatus.SentToBiller, PaymentEvent.BillerConfirmed, PaymentStatus.Completed)]
    [InlineData(PaymentStatus.SentToBiller, PaymentEvent.BillerRefused, PaymentStatus.Failed)]
    [InlineData(PaymentStatus.SentToBiller, PaymentEvent.TimedOut, PaymentStatus.Unknown)]
    [InlineData(PaymentStatus.Unknown, PaymentEvent.BillerConfirmed, PaymentStatus.Completed)]
    [InlineData(PaymentStatus.Unknown, PaymentEvent.BillerRefused, PaymentStatus.Failed)]
    [InlineData(PaymentStatus.Failed, PaymentEvent.HoldReleased, PaymentStatus.Refunded)]
    public void AllowedTransition_MovesToExpectedState(PaymentStatus from, PaymentEvent trigger, PaymentStatus expected)
    {
        Assert.Equal(expected, PaymentState.For(from).On(trigger));
    }

    [Fact]
    public void EveryOtherCombination_IsRejected()
    {
        var allowed = 0;
        var refused = 0;
        foreach (var from in Enum.GetValues<PaymentStatus>())
        {
            foreach (var trigger in Enum.GetValues<PaymentEvent>())
            {
                try
                {
                    PaymentState.For(from).On(trigger);
                    allowed++;
                }
                catch (InvalidTransitionException)
                {
                    refused++;
                }
            }
        }

        Assert.Equal(9, allowed);
        Assert.Equal((8 * 7) - 9, refused);
    }
}
