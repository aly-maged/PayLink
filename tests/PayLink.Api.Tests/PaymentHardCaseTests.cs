using Microsoft.Extensions.Options;
using Npgsql;
using PayLink.Api.Fees;
using PayLink.Api.Fraud;
using PayLink.Api.Payments;
using PayLink.Api.Wallets;

namespace PayLink.Api.Tests;

/// <summary>Runs only when PAYLINK_TEST_DB points at a migrated PostgreSQL database.</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PAYLINK_TEST_DB") is null) Skip = "PAYLINK_TEST_DB is not set.";
    }
}

public class PaymentHardCaseTests
{
    private static readonly Guid Electricity = new("20000000-0000-0000-0000-000000000001");

    private static NpgsqlDataSource Db() => NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("PAYLINK_TEST_DB")!);

    private sealed class Snapshot<T>(T value) : IOptionsSnapshot<T>
        where T : class
    {
        public T Value => value;
        public T Get(string? name) => value;
    }

    private static PaymentService Service(NpgsqlDataSource db) => new(db, new WalletLedger(),
        new Snapshot<FeeOptions>(FeeTests.Options()), new Snapshot<LimitOptions>(FraudCheckTests.Limits()), TimeProvider.System);

    private static PayRequest Bill(Guid customer, decimal amount = 350m, Guid? agent = null) =>
        new(customer, Electricity, amount, agent, new() { ["meterNumber"] = "12345" });

    private static async Task<(Guid UserId, Guid WalletId)> Customer(NpgsqlDataSource db, decimal balance)
    {
        var wallets = new WalletService(db);
        var account = await wallets.CreateAccountAsync(new("Sara Test", $"+20{Guid.NewGuid():N}"[..20]), default);
        await wallets.TopUpAsync(account.WalletId, new(balance, "SIMULATED_CARD", null), default);
        return (account.UserId, account.WalletId);
    }

    private static async Task<decimal> Scalar(NpgsqlDataSource db, string sql, Guid id)
    {
        await using var connection = await db.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return Convert.ToDecimal(await command.ExecuteScalarAsync());
    }

    private const string Payments = "SELECT COUNT(*) FROM payments WHERE customer_id = @id;";
    private const string Holds = "SELECT COUNT(*) FROM holds h JOIN payments p ON p.id = h.payment_id WHERE p.customer_id = @id;";

    [PostgresFact]
    public async Task HardCase1_RepeatedRequest_ChargesOnceAndReturnsTheFirstResult()
    {
        var db = Db();
        var (user, wallet) = await Customer(db, 1000m);

        var first = await Service(db).PayAsync(Bill(user), "key-1", default);
        var second = await Service(db).PayAsync(Bill(user, 350.00m), "key-1", default);

        Assert.Equal("FUNDS_HELD", first.Payment.Status);
        Assert.Equal(first.Payment, second.Payment);
        Assert.True(second.Replayed);
        Assert.Equal(1m, await Scalar(db, Holds, user));
        var balance = await new WalletService(db).GetBalanceAsync(wallet, default);
        Assert.Equal(647.50m, balance!.AvailableBalance);
        Assert.Equal(352.50m, balance.HeldBalance);
    }

    [PostgresFact]
    public async Task HardCase1_SimultaneousDuplicates_CreateOnePayment()
    {
        var db = Db();
        var (user, _) = await Customer(db, 5000m);

        var results = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => Task.Run(() => Service(db).PayAsync(Bill(user), "same-key", default))));

        Assert.Single(results.Select(r => r.Payment.PaymentId).Distinct());
        Assert.Equal(1m, await Scalar(db, Payments, user));
        Assert.Equal(1m, await Scalar(db, Holds, user));
    }

    [PostgresFact]
    public async Task SameKeyWithDifferentContent_IsAConflict()
    {
        var db = Db();
        var (user, _) = await Customer(db, 1000m);
        await Service(db).PayAsync(Bill(user), "key-1", default);

        await Assert.ThrowsAsync<IdempotencyConflictException>(() => Service(db).PayAsync(Bill(user, 100m), "key-1", default));

        Assert.Equal(1m, await Scalar(db, Payments, user));
    }

    [PostgresFact]
    public async Task HardCase4_TwoPaymentsAtOnce_OneIsRejectedAndBalanceStaysPositive()
    {
        var db = Db();
        // Repeat: a race that only sometimes loses would slip through a single attempt.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var (user, wallet) = await Customer(db, 400m);

            var results = await Task.WhenAll(
                Task.Run(() => Service(db).PayAsync(Bill(user), "a", default)),
                Task.Run(() => Service(db).PayAsync(Bill(user), "b", default)));

            var statuses = string.Join(",", results.Select(r => r.Payment.Status).Order());
            Assert.Equal("FUNDS_HELD,REJECTED", statuses);
            var balance = await new WalletService(db).GetBalanceAsync(wallet, default);
            Assert.Equal(47.50m, balance!.AvailableBalance);
        }
    }

    [PostgresFact]
    public async Task SixthPaymentInAMinute_IsRejectedAndAccountStaysBlocked()
    {
        var db = Db();
        var (user, _) = await Customer(db, 1000m);
        for (var i = 1; i <= 5; i++)
            Assert.Equal("FUNDS_HELD", (await Service(db).PayAsync(Bill(user, 10m), $"k{i}", default)).Payment.Status);

        var sixth = await Service(db).PayAsync(Bill(user, 10m), "k6", default);
        var seventh = await Service(db).PayAsync(Bill(user, 10m), "k7", default);

        Assert.Equal("REJECTED", sixth.Payment.Status);
        Assert.Equal("account blocked", seventh.Payment.Reason!);
    }

    [PostgresFact]
    public async Task Release_ReturnsTheHeldMoneyOnlyOnce()
    {
        var db = Db();
        var (user, wallet) = await Customer(db, 1000m);
        var paymentId = (await Service(db).PayAsync(Bill(user), "k", default)).Payment.PaymentId;

        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var ledger = new WalletLedger();
        Assert.True(await ledger.ReleaseAsync(connection, transaction, paymentId, "test", "biller refused", default));
        Assert.False(await ledger.ReleaseAsync(connection, transaction, paymentId, "test", "again", default));
        await transaction.CommitAsync();

        var balance = await new WalletService(db).GetBalanceAsync(wallet, default);
        Assert.Equal(1000m, balance!.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);
    }

    [PostgresFact]
    public async Task Capture_ChargesOnceAndSplitsFeeAndCommission()
    {
        var db = Db();
        var (user, wallet) = await Customer(db, 1000m);
        var (agent, agentWallet) = await Customer(db, 1m);
        await using var connection = await db.OpenConnectionAsync();
        await using (var promote = new NpgsqlCommand("UPDATE users SET role = 'AGENT' WHERE id = @id;", connection))
        {
            promote.Parameters.AddWithValue("id", agent);
            await promote.ExecuteNonQueryAsync();
        }

        var paymentId = (await Service(db).PayAsync(Bill(user, agent: agent), "k", default)).Payment.PaymentId;

        await using var transaction = await connection.BeginTransactionAsync();
        var ledger = new WalletLedger();
        Assert.True(await ledger.CaptureAsync(connection, transaction, paymentId, 2.50m, agentWallet, 1.00m, "test", "confirmed", default));
        Assert.False(await ledger.CaptureAsync(connection, transaction, paymentId, 2.50m, agentWallet, 1.00m, "test", "again", default));
        await transaction.CommitAsync();

        var balance = await new WalletService(db).GetBalanceAsync(wallet, default);
        Assert.Equal(647.50m, balance!.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);
        Assert.Equal(2m, (await new WalletService(db).GetBalanceAsync(agentWallet, default))!.AvailableBalance);
        // PayLink keeps the fee minus the commission it paid.
        Assert.Equal(1.50m, await Scalar(db,
            "SELECT SUM(amount) FROM ledger_entries WHERE payment_id = @id AND wallet_id = '00000000-0000-0000-0000-000000000001';", paymentId));
    }

    [Fact]
    public void CairoDay_HandlesTheMissingMidnightWhenSummerTimeStarts()
    {
        var start = CairoCalendar.StartOfDayUtc(new DateTimeOffset(2026, 4, 24, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateTimeOffset(2026, 4, 23, 22, 0, 0, TimeSpan.Zero), start);
    }
}
