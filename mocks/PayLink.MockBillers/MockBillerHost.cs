using System.Collections.Concurrent;
using System.Globalization;
using System.Xml.Linq;

namespace PayLink.MockBillers;

/// <summary>
/// Mock ElectroCo (API v2), AquaCo and TopUpNet in one program, each under its own path.
/// Failing on purpose: a number ending in 000 is refused, one ending in 999 answers after SlowSeconds.
/// </summary>
public static class MockBillerHost
{
    public const decimal DefaultBill = 350.00m;

    public static void Main(string[] args) => Build(args).Run();

    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var app = builder.Build();
        var slow = TimeSpan.FromSeconds(app.Configuration.GetValue("SlowSeconds", 12));
        Task DelayIfSlow(string number) => number.EndsWith("999") ? Task.Delay(slow) : Task.CompletedTask;

        // What each biller decided, by PayLink reference, for the status queries.
        var decided = new ConcurrentDictionary<string, string>();

        // The bill of each meter or account number; every other number owes DefaultBill (350.00 EGP, brief 2.2).
        // POST /test/bills/{number}/{amount} sets one, so a test can pay a bill of any size (D-16 needs payment = bill).
        var bills = new ConcurrentDictionary<string, decimal>();
        decimal BillFor(string number) => bills.GetValueOrDefault(number, DefaultBill);
        app.MapPost("/test/bills/{number}/{amount}", (string number, string amount) =>
        {
            if (!decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) || value <= 0 || decimal.Round(value, 2) != value)
                return Results.BadRequest(new { error = "amount must be positive with at most two decimals" });
            bills[number] = value;
            return Results.Ok();
        });
        string Known(string reference) => decided.GetValueOrDefault(reference, "not_found");

        // Notification providers. POST /notifications/sms/down and /up simulate hard case 5.
        var down = new ConcurrentDictionary<string, bool>();
        var sent = new ConcurrentQueue<object>();
        app.MapPost("/notifications/{channel}", (string channel, SentMessage message) =>
        {
            if (down.ContainsKey(channel)) return Results.StatusCode(503);
            sent.Enqueue(new { channel, message.PhoneNumber, message.Text });
            return Results.Ok();
        });
        app.MapPost("/notifications/{channel}/down", (string channel) => { down[channel] = true; return Results.Ok(); });
        app.MapPost("/notifications/{channel}/up", (string channel) => { down.TryRemove(channel, out _); return Results.Ok(); });
        app.MapGet("/notifications/sent", () => sent.ToArray());

        app.MapPost("/aquaco/status", async (HttpRequest request) =>
        {
            var reference = (await ReadXmlAsync(request)).Element("TxnRef")!.Value;
            return Xml(new XElement("PayResponse", new XElement("ResultCode", Known(reference))));
        });
        app.MapGet("/topupnet/topups/{reference}", (string reference) => Results.Ok(new { status = Known(reference) }));

        // ElectroCo v2 (signed requests, piasters): see ElectroCoV2Mock.cs.
        ElectroCoV2Mock.Map(app, decided, DelayIfSlow, BillFor);

        app.MapPost("/aquaco/inquiry", async (HttpRequest request) =>
        {
            var account = (await ReadXmlAsync(request)).Element("AcctNo")!.Value;
            return Xml(new XElement("InquiryResponse", new XElement("DueAmt", BillFor(account).ToString("0.00", CultureInfo.InvariantCulture))));
        });
        app.MapPost("/aquaco/payments", async (HttpRequest request) =>
        {
            var body = await ReadXmlAsync(request);
            var account = body.Element("AcctNo")!.Value;
            var amount = decimal.Parse(body.Element("Amt")!.Value, CultureInfo.InvariantCulture);
            var code = account.EndsWith("000") ? "17" : amount > BillFor(account) ? "51" : "00";
            decided[body.Element("TxnRef")!.Value] = code;
            await DelayIfSlow(account);
            return Xml(new XElement("PayResponse", new XElement("ResultCode", code)));
        });

        app.MapPost("/topupnet/topups", async (TopUpOrder order, ILogger<TopUpOrder> logger) =>
        {
            decided[order.Reference] = order.Msisdn.EndsWith("000") ? "failed" : "success";
            await DelayIfSlow(order.Msisdn);
            var callbackUrl = app.Configuration["CallbackUrl"];
            if (callbackUrl is not null) _ = CallBackAsync(app.Configuration, callbackUrl, order, logger);
            return Results.Accepted(value: new { status = "accepted" });
        });

        return app;
    }

    private static async Task CallBackAsync(IConfiguration configuration, string url, TopUpOrder order, ILogger logger)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(configuration.GetValue("CallbackDelaySeconds", 5)));
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Add("X-Callback-Token", configuration["CallbackToken"]);
            var status = order.Msisdn.EndsWith("000") ? "failed" : "success";
            await client.PostAsJsonAsync(url, new { reference = order.Reference, status });
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Callback for {Reference} failed", order.Reference);
        }
    }

    private static async Task<XElement> ReadXmlAsync(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body);
        return XElement.Parse(await reader.ReadToEndAsync());
    }

    private static IResult Xml(XElement element) => Results.Content(element.ToString(), "application/xml");
}

public sealed record SentMessage(string PhoneNumber, string Text);
public sealed record TopUpOrder(string Reference, string Msisdn, decimal Amount);
