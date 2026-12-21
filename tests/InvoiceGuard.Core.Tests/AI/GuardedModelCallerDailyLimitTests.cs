using System.Text.Json;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Tests.Fixtures;

namespace InvoiceGuard.Core.Tests.AI;

public class GuardedModelCallerDailyLimitTests
{
    private static readonly DateTimeOffset Noon = new(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryAuditLog _audit = new();
    private readonly InvoiceGuardOptions _options = TestOptions.Valid();
    private readonly MutableTimeProvider _clock = new(Noon);

    private static ModelRequest Request() => new(
        "test-model", "sys", [], "hi", JsonDocument.Parse("{}").RootElement, 100, "low");

    private GuardedModelCaller Caller(IModelClient c, IAuditLog? audit = null) => new(c, audit ?? _audit, _options, _clock);

    private static ModelCallAudit Row(DateTimeOffset at, decimal cost) =>
        new(at, "old", "extractor", "m", "m", 1, 1, 0, 0, 1, cost, "end_turn");

    [Fact]
    public async Task CallAsync_CallsTodayReachLimit_SkipsWithoutCallingOrAuditing()
    {
        _options.MaxDailyModelCalls = 2;
        _audit.Entries.AddRange([Row(Noon.AddHours(-3), 0m), Row(Noon.AddHours(-1), 0m)]);
        var client = FakeModelClient.ReturningText("{}");

        var r = await Caller(client).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.SkippedDailyLimit, r.Status);
        Assert.Null(r.Response);
        Assert.NotNull(r.Error);
        Assert.Empty(client.Requests);
        Assert.Equal(2, _audit.Entries.Count);
    }

    [Fact]
    public async Task CallAsync_CallsTodayBelowLimit_Calls()
    {
        _options.MaxDailyModelCalls = 3;
        _audit.Entries.AddRange([Row(Noon.AddHours(-3), 0m), Row(Noon.AddHours(-1), 0m)]);

        var r = await Caller(FakeModelClient.ReturningText("{}")).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.Completed, r.Status);
    }

    [Fact]
    public async Task CallAsync_CostTodayEqualsLimit_Skips()
    {
        _options.MaxCostPerInvoiceUsd = 1m;
        _options.MaxDailyCostUsd = 5m;
        _audit.Entries.Add(Row(Noon.AddHours(-1), 5m));
        var client = FakeModelClient.ReturningText("{}");

        var r = await Caller(client).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.SkippedDailyLimit, r.Status);
        Assert.Empty(client.Requests);
    }

    [Fact]
    public async Task CallAsync_CostTodayJustBelowLimit_Calls()
    {
        _options.MaxDailyCostUsd = 5m;
        _audit.Entries.Add(Row(Noon.AddHours(-1), 4.99m));

        var r = await Caller(FakeModelClient.ReturningText("{}")).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.Completed, r.Status);
    }

    [Fact]
    public async Task CallAsync_UsageFromYesterday_IsNotCounted()
    {
        _options.MaxDailyModelCalls = 1;
        _audit.Entries.Add(Row(new DateTimeOffset(2026, 5, 9, 23, 59, 59, TimeSpan.Zero), 100m));

        var r = await Caller(FakeModelClient.ReturningText("{}")).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.Completed, r.Status);
    }

    [Fact]
    public async Task CallAsync_UsageAtMidnightUtc_IsCounted()
    {
        _options.MaxDailyModelCalls = 1;
        _audit.Entries.Add(Row(new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero), 0m));

        var r = await Caller(FakeModelClient.ReturningText("{}")).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.SkippedDailyLimit, r.Status);
    }

    [Fact]
    public async Task CallAsync_ClockPassesMidnightUtc_LimitResets()
    {
        _options.MaxDailyModelCalls = 1;
        var client = FakeModelClient.ReturningText("{}");
        var caller = Caller(client);
        Assert.Equal(CallStatus.Completed, (await caller.CallAsync(new InvoiceRun("a", 1m), "x", Request())).Status);
        Assert.Equal(CallStatus.SkippedDailyLimit, (await caller.CallAsync(new InvoiceRun("b", 1m), "x", Request())).Status);

        _clock.Advance(TimeSpan.FromHours(12.5));

        Assert.Equal(CallStatus.Completed, (await caller.CallAsync(new InvoiceRun("c", 1m), "x", Request())).Status);
    }

    [Fact]
    public async Task CallAsync_LocalOffsetClock_UsesUtcDay()
    {
        // 2026-05-10 01:00 at +05:00 is 2026-05-09 20:00 UTC; an entry at 2026-05-09 19:00 UTC is the same UTC day.
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 5, 10, 1, 0, 0, TimeSpan.FromHours(5)));
        _options.MaxDailyModelCalls = 1;
        _audit.Entries.Add(Row(new DateTimeOffset(2026, 5, 9, 19, 0, 0, TimeSpan.Zero), 0m));

        var r = await new GuardedModelCaller(FakeModelClient.ReturningText("{}"), _audit, _options, clock)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.SkippedDailyLimit, r.Status);
    }

    [Fact]
    public async Task CallAsync_UsageReadThrows_FailsClosedWithoutCalling()
    {
        var log = new ThrowingUsageAuditLog(new IOException("db locked"));
        var client = FakeModelClient.ReturningText("{}");

        var r = await Caller(client, log).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.SkippedDailyLimit, r.Status);
        Assert.Contains("db locked", r.Error);
        Assert.Empty(client.Requests);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task CallAsync_UsageReadCancelled_Propagates()
    {
        var log = new ThrowingUsageAuditLog(new OperationCanceledException());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Caller(FakeModelClient.ReturningText("{}"), log).CallAsync(new InvoiceRun("r", 1m), "extractor", Request()));
    }

    [Fact]
    public async Task CallAsync_OverInvoiceCapAndDailyLimit_ReportsCostCapFirst()
    {
        _options.MaxDailyModelCalls = 1;
        _audit.Entries.Add(Row(Noon.AddHours(-1), 0m));
        var run = new InvoiceRun("r", 1m);
        run.AddCost(1m);

        var r = await Caller(FakeModelClient.ReturningText("{}")).CallAsync(run, "extractor", Request());

        Assert.Equal(CallStatus.SkippedCostCap, r.Status);
    }

    [Fact]
    public async Task CallAsync_UsageReadThrowsForCappedRun_DoesNotReadUsage()
    {
        var log = new ThrowingUsageAuditLog(new IOException("never read"));
        var run = new InvoiceRun("r", 1m);
        run.AddCost(1m);

        var r = await Caller(FakeModelClient.ReturningText("{}"), log).CallAsync(run, "extractor", Request());

        Assert.Equal(CallStatus.SkippedCostCap, r.Status);
    }

    [Fact]
    public async Task CallAsync_LastCallOfTheDay_IsAllowedThenNextIsSkipped()
    {
        _options.MaxDailyModelCalls = 2;
        _audit.Entries.Add(Row(Noon.AddHours(-1), 0m));
        var client = FakeModelClient.ReturningText("{}");
        var caller = Caller(client);

        var first = await caller.CallAsync(new InvoiceRun("a", 1m), "x", Request());
        var second = await caller.CallAsync(new InvoiceRun("b", 1m), "x", Request());

        Assert.Equal(CallStatus.Completed, first.Status);
        Assert.Equal(CallStatus.SkippedDailyLimit, second.Status);
        Assert.Single(client.Requests);
    }
}
