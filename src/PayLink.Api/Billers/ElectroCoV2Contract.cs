using System.Text.Json.Serialization;

namespace PayLink.Api.Billers;

// ElectroCo API v2 wire contract. Nothing outside the ElectroCo integration refers to these types.

public sealed record ElectroCoInquiryRequest(
    [property: JsonPropertyName("subscriber_meter_id")] string SubscriberMeterId);

public sealed record ElectroCoPaymentRequest(
    [property: JsonPropertyName("merchant_reference")] string MerchantReference,
    [property: JsonPropertyName("subscriber_meter_id")] string SubscriberMeterId,
    [property: JsonPropertyName("amount_piasters")] long AmountPiasters);

/// <summary>Values of <c>transaction_status</c> and the <c>response_code</c>s that go with them.</summary>
public static class ElectroCoV2
{
    public const string Ok = "00";
    public const string DeclinedClosedMeter = "05";
    public const string DeclinedUnknownMeter = "14";
    public const string NotFound = "25";

    public const string Settled = "SETTLED";
    public const string Declined = "DECLINED";
    public const string StatusNotFound = "NOT_FOUND";
}
