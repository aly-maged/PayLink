namespace PayLink.Api.Payments;

public sealed record InquiryRequest(Guid ServiceId, Dictionary<string, string>? Inputs, decimal? Amount);
public sealed record InquiryResponse(Guid ServiceId, decimal Amount, decimal Fee, decimal Total);
public sealed record PayRequest(Guid ServiceId, Dictionary<string, string>? Inputs, decimal Amount);
public sealed record AgentPayRequest(Guid CustomerId, Guid ServiceId, Dictionary<string, string>? Inputs, decimal Amount);

public sealed record PaymentResponse(Guid Id, string Reference, Guid CustomerId, decimal Amount, decimal Fee, decimal Total,
    string Status, string? FailureReason, string Message, Guid? AgentId = null, decimal? Commission = null);

public sealed record AgentPaymentSummaryResponse(Guid Id, string Reference, Guid CustomerId, string CustomerName, string ServiceName,
    decimal Amount, decimal Fee, decimal Total, decimal? Commission, string Status, string? FailureReason, DateTimeOffset CreatedAt);

public sealed record PaymentEventResponse(string EventType, string? FromStatus, string? ToStatus, string? Detail, DateTimeOffset At);
public sealed record PaymentDetailResponse(PaymentResponse Payment, IReadOnlyList<PaymentEventResponse> History, IReadOnlyList<NotificationResponse> Notifications);

/// <summary>A request the payment flow cannot accept; no payment is created (D-23).</summary>
public sealed class PaymentRequestException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed record NotificationResponse(string Channel, string Template, string Status, int Attempts);
