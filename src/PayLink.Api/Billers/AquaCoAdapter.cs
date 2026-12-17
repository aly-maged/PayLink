using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace PayLink.Api.Billers;

/// <summary>AquaCo: SOAP-style XML over HTTP with its own field names and result codes.</summary>
public sealed class AquaCoAdapter(HttpClient http, ILogger<AquaCoAdapter> logger) : HttpBillerAdapter(http, logger)
{
    public override string Key => "aquaco";

    protected override async Task<decimal?> InquireCoreAsync(IReadOnlyDictionary<string, string> inputs, CancellationToken ct)
    {
        var reply = await PostAsync("inquiry", new XElement("InquiryRequest", new XElement("AcctNo", inputs["account_number"])), ct);
        return reply.Element("DueAmt") is { } due ? decimal.Parse(due.Value, CultureInfo.InvariantCulture) : null;
    }

    protected override async Task<BillerResult> PayCoreAsync(BillerPayment payment, CancellationToken ct)
    {
        var reply = await PostAsync("payments", new XElement("PayRequest",
            new XElement("TxnRef", payment.Reference),
            new XElement("AcctNo", payment.Inputs["account_number"]),
            new XElement("Amt", payment.Amount.ToString("0.00", CultureInfo.InvariantCulture))), ct);

        return Read(reply);
    }

    protected override async Task<BillerResult> QueryCoreAsync(string reference, CancellationToken ct) =>
        Read(await PostAsync("status", new XElement("StatusRequest", new XElement("TxnRef", reference)), ct));

    private static BillerResult Read(XElement reply) =>
        reply.Element("ResultCode")?.Value switch
        {
            "00" => new BillerResult(BillerOutcome.Confirmed),
            "17" => new BillerResult(BillerOutcome.Refused, "AquaCo refused: the account cannot accept payments."),
            "51" => new BillerResult(BillerOutcome.Refused, "AquaCo refused: the amount is above the bill."),
            _ => new BillerResult(BillerOutcome.NoAnswer),
        };

    private async Task<XElement> PostAsync(string path, XElement body, CancellationToken ct)
    {
        using var content = new StringContent(body.ToString(), Encoding.UTF8, "application/xml");
        using var response = await Http.PostAsync(path, content, ct);
        response.EnsureSuccessStatusCode();
        return XElement.Parse(await response.Content.ReadAsStringAsync(ct));
    }
}
