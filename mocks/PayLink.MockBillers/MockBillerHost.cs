using System.Collections.Concurrent;
using System.Globalization;
using System.Xml.Linq;

namespace PayLink.MockBillers;

/// <summary>
/// Mock ElectroCo, AquaCo and TopUpNet in one program, each under its own path.
/// Failing on purpose: a number ending in 000 is refused, one ending in 999 answers after SlowSeconds.
/// </summary>
public static class MockBillerHost
{
    public static void Main(string[] args) => Build(args).Run();

    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var app = builder.Build();
        var slow = TimeSpan.FromSeconds(app.Configuration.GetValue("SlowSeconds", 12));
        Task DelayIfSlow(string number) => number.EndsWith("999") ? Task.Delay(slow) : Task.CompletedTask;

        // What each biller decided, by PayLink reference, for the status queries.
        var decided = new ConcurrentDictionary<string, string>();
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

        app.MapGet("/electroco/payments/{reference}", (string reference) => Results.Ok(new { status = Known(reference), reason = "meter is closed" }));
        app.MapPost("/aquaco/status", async (HttpRequest request) =>
        {
            var reference = (await ReadXmlAsync(request)).Element("TxnRef")!.Value;
            return Xml(new XElement("PayResponse", new XElement("ResultCode", Known(reference))));
        });
        app.MapGet("/topupnet/topups/{reference}", (string reference) => Results.Ok(new { status = Known(reference) }));

        app.MapPost("/electroco/inquiry", (ElectroInquiry r) => Results.Ok(new { amountDue = 350.00m }));
        app.MapPost("/electroco/payments", async (ElectroPayment r) =>
        {
            decided[r.Reference] = r.MeterNumber.EndsWith("000") ? "refused" : "paid";
            await DelayIfSlow(r.MeterNumber);
            return r.MeterNumber.EndsWith("000")
                ? Results.Ok(new { status = "refused", reason = "meter is closed" })
                : Results.Ok(new { status = "paid", reason = "" });
        });

        app.MapPost("/aquaco/inquiry", async (HttpRequest request) =>
        {
            await ReadXmlAsync(request);
            return Xml(new XElement("InquiryResponse", new XElement("DueAmt", "350.00")));
        });
        app.MapPost("/aquaco/payments", async (HttpRequest request) =>
        {
            var body = await ReadXmlAsync(request);
            var account = body.Element("AcctNo")!.Value;
            var amount = decimal.Parse(body.Element("Amt")!.Value, CultureInfo.InvariantCulture);
            var code = account.EndsWith("000") ? "17" : amount > 350.00m ? "51" : "00";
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
public sealed record ElectroInquiry(string MeterNumber);
public sealed record ElectroPayment(string Reference, string MeterNumber, decimal Amount);
public sealed record TopUpOrder(string Reference, string Msisdn, decimal Amount);
