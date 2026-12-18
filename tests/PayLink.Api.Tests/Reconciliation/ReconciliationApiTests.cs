using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.Reconciliation;

namespace PayLink.Api.Tests.Reconciliation;

/// <summary>Reconciliation against the real API and database. Each run is processed by hand.</summary>
public class ReconciliationApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _client;

    public ReconciliationApiTests(WebApplicationFactory<Program> factory)
    {
        _app = TestApp.Create(factory);
        _client = _app.CreateClient();
    }

    // Long before any test payment, so MISSING_FROM_FILE cannot pick up other tests' payments.
    private static DateOnly QuietDate => new(1970, 1, 1);

    private async Task ProcessAsync(Guid runId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ReconciliationService>().ProcessAsync(runId, null, CancellationToken.None);
    }

    private async Task<Guid> SubmitAsync(DateOnly date, string csv, string biller = "ELECTROCO")
    {
        var response = await TestApp.SubmitAsync(_client, biller, date, csv);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static List<string> Differences(JsonElement report, string reference) =>
        report.GetProperty("discrepancies").EnumerateArray()
            .Where(d => d.GetProperty("reference").GetString() == reference)
            .Select(d => d.GetProperty("type").GetString()!).ToList();

    // Everything a refund or a correction would touch.
    private static Task<object?> SnapshotAsync(Guid paymentId) => TestApp.SqlAsync("""
        SELECT concat_ws('|', p.status, p.updated_at, p.amount,
            (SELECT count(*) FROM refunds r WHERE r.payment_id = p.id),
            (SELECT count(*) FROM ledger_entries l WHERE l.payment_id = p.id),
            (SELECT count(*) FROM payment_events e WHERE e.payment_id = p.id),
            (SELECT h.status FROM holds h WHERE h.payment_id = p.id),
            (SELECT sum(l.amount) FROM ledger_entries l JOIN wallets w ON w.id = l.wallet_id
             WHERE w.user_id = p.customer_id AND l.bucket = 'AVAILABLE'))
        FROM payments p WHERE p.id = @id
        """, paymentId);

    [RequiresDatabaseFact]
    public async Task HardCase7_SettlementListsFailedPayment_IsFlaggedForReview_AndNothingChanges()
    {
        // AquaCo refuses the number ending in 000: PayLink marks it FAILED and releases the hold (REFUNDED).
        var payment = await TestApp.PayAsync(_client, TestApp.Water, "123000");
        Assert.Equal("REFUNDED", payment.Status);
        var before = await SnapshotAsync(payment.Id);

        var runId = await SubmitAsync(QuietDate, $"reference,amount,status\n{payment.Reference},350.00,SETTLED\n", "AQUACO");
        await ProcessAsync(runId);

        var report = await TestApp.ReportAsync(_client, runId);
        Assert.Equal("COMPLETED", report.GetProperty("status").GetString());
        var item = Assert.Single(report.GetProperty("discrepancies").EnumerateArray());
        Assert.Equal("SETTLED_BUT_FAILED", item.GetProperty("type").GetString());
        Assert.Equal("OPEN", item.GetProperty("reviewStatus").GetString());
        Assert.Equal(payment.Id, item.GetProperty("paymentId").GetGuid());
        Assert.Equal(before, await SnapshotAsync(payment.Id));
    }

    [RequiresDatabaseFact]
    public async Task HardCase7_PaymentStillInFailedState_IsFlagged_AndStaysFailed()
    {
        var payment = await TestApp.PayAsync(_client, TestApp.Electricity, "123456");
        await TestApp.SqlAsync("UPDATE payments SET status = 'FAILED' WHERE id = @id", payment.Id);
        var before = await SnapshotAsync(payment.Id);

        var runId = await SubmitAsync(QuietDate, $"reference,amount,status\n{payment.Reference},350.00,SETTLED\n");
        await ProcessAsync(runId);

        Assert.Equal(new[] { "SETTLED_BUT_FAILED" }, Differences(await TestApp.ReportAsync(_client, runId), payment.Reference));
        Assert.Equal(before, await SnapshotAsync(payment.Id));
    }

    [RequiresDatabaseFact]
    public async Task Report_ListsMissingRecords_AndAmountMismatch()
    {
        var mismatch = await TestApp.PayAsync(_client, TestApp.Electricity, "123456");
        var missing = await TestApp.PayAsync(_client, TestApp.Electricity, "654321");
        var date = new DateOnly(1990, 1, 1).AddDays(Random.Shared.Next(0, 7000));
        await TestApp.SqlAsync($"""
            UPDATE payment_events SET occurred_at = TIMESTAMPTZ '{date:yyyy-MM-dd} 10:00:00+00'
            WHERE payment_id = @id AND to_status = 'COMPLETED'
            """, missing.Id);
        var unknown = "PL-" + Guid.NewGuid().ToString("N").ToUpperInvariant();

        var runId = await SubmitAsync(date, $"reference,amount,status\n{mismatch.Reference},349.00,SETTLED\n{unknown},5.00,SETTLED\n");
        await ProcessAsync(runId);

        var report = await TestApp.ReportAsync(_client, runId);
        Assert.Equal(new[] { "AMOUNT_MISMATCH" }, Differences(report, mismatch.Reference));
        Assert.Equal(new[] { "UNKNOWN_TO_PAYLINK" }, Differences(report, unknown));
        Assert.Equal(new[] { "MISSING_FROM_FILE" }, Differences(report, missing.Reference));
        Assert.Equal(0, report.GetProperty("matchedRecords").GetInt32());
    }

    [RequiresDatabaseFact]
    public async Task SameFileTwice_IsRejected_AndProcessingTwiceAddsNothing()
    {
        var csv = $"reference,amount,status\nPL-{Guid.NewGuid():N},5.00,SETTLED\n";
        var runId = await SubmitAsync(QuietDate, csv);

        var again = await TestApp.SubmitAsync(_client, "ELECTROCO", QuietDate, csv.Replace("\n", "\r\n"));
        await ProcessAsync(runId);
        await ProcessAsync(runId);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(runId, (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        Assert.Equal(1L, await TestApp.SqlAsync("SELECT count(*) FROM reconciliation_items WHERE settlement_file_id = @id", runId));
    }

    [RequiresDatabaseFact]
    public async Task InvalidFile_IsBadRequest_AndCustomerIsForbidden()
    {
        var invalid = await TestApp.SubmitAsync(_client, "ELECTROCO", QuietDate, "nonsense");
        var customer = (await TestApp.RegisterCustomerAsync(_client)).UserId;
        var forbidden = await TestApp.SubmitAsync(_client, "ELECTROCO", QuietDate, "nonsense", customer);

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
}
