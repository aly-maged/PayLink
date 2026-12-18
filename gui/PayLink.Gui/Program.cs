using System.Diagnostics;

// PayLink GUI host: serves the web GUI (wwwroot) and forwards /api/* to the PayLink API, so the browser
// talks to a single origin and the API needs no CORS changes. It holds no business logic and no data.

var builder = WebApplication.CreateBuilder(args);
var apiBase = builder.Configuration["Gui:ApiBaseUrl"] ?? "http://localhost:5100";
if (!apiBase.EndsWith('/')) apiBase += "/";

builder.Services.AddHttpClient("api", client =>
{
    client.BaseAddress = new Uri(apiBase);
    client.Timeout = TimeSpan.FromSeconds(60); // the API waits up to ~12 s for a biller
});

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

// Public, non-secret GUI settings.
app.MapGet("/gui-config", () => Results.Ok(new { apiBaseUrl = apiBase }));

// Is the PayLink API reachable? (GET / answers "PayLink API is running".)
app.MapGet("/gui-health", async (IHttpClientFactory factory, CancellationToken ct) =>
{
    try
    {
        var response = await factory.CreateClient("api").GetAsync("", ct);
        return Results.Json(new { online = response.IsSuccessStatusCode, status = (int)response.StatusCode, apiBaseUrl = apiBase });
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
    {
        return Results.Json(new { online = false, status = 0, apiBaseUrl = apiBase });
    }
});

var forwardedRequestHeaders = new[] { "Authorization", "Idempotency-Key", "X-Callback-Token" };

app.Map("/api/{**path}", async (HttpContext context, IHttpClientFactory factory) =>
{
    var target = "api/" + (context.Request.RouteValues["path"] as string) + context.Request.QueryString;
    using var upstream = new HttpRequestMessage(new HttpMethod(context.Request.Method), target);

    foreach (var name in forwardedRequestHeaders)
        if (context.Request.Headers.TryGetValue(name, out var value)) upstream.Headers.TryAddWithoutValidation(name, value.ToArray());

    if (context.Request.ContentLength is > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
    {
        upstream.Content = new StreamContent(context.Request.Body);
        if (context.Request.ContentType is { } contentType)
            upstream.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
    }

    try
    {
        using var response = await factory.CreateClient("api")
            .SendAsync(upstream, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
        context.Response.StatusCode = (int)response.StatusCode;
        if (response.Content.Headers.ContentType is { } type) context.Response.ContentType = type.ToString();
        await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !context.RequestAborted.IsCancellationRequested)
    {
        context.Response.StatusCode = StatusCodes.Status502BadGateway;
        await context.Response.WriteAsJsonAsync(new { error = $"The PayLink API is not reachable at {apiBase}. Is it running?" });
    }
});

app.MapFallbackToFile("index.html");

if (app.Configuration.GetValue("Gui:OpenBrowser", false) && !args.Contains("--no-browser"))
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        var url = app.Urls.FirstOrDefault() ?? "http://localhost:5300";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { Console.WriteLine($"Open {url} in your browser."); }
    });
}

app.Run();
