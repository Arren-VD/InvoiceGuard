using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Domain;
using InvoiceGuard.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;

namespace InvoiceGuard.Infrastructure.Tests.Sqlite;

public class SqliteAuditQueriesTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"ig-queries-{Guid.NewGuid():N}.db");
    private string Cs => $"Data Source={_path};Pooling=False";

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch { }
    }

    private void Exec(string sql)
    {
        using var c = new SqliteConnection(Cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var c = new SqliteConnection(Cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    private static readonly DateTimeOffset T0 = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private static DecisionAudit Decision(
        string run = "run", string file = "inv.pdf", DecisionOutcome outcome = DecisionOutcome.AutoApproved,
        string? vendorId = "V1", string? vendorName = "Vendor One", string? invoice = "INV-1",
        Money? total = null, decimal cost = 0.0105m, DateTimeOffset? at = null, IReadOnlyList<DecisionReason>? reasons = null) =>
        new(at ?? T0, run, file, vendorId, vendorName, invoice, total ?? new Money(121.00m, "EUR"), outcome,
            reasons ?? [], cost);

    private static ModelCallAudit Call(string run, decimal cost, string? served = "m", string requested = "req",
        int input = 10, int output = 20, long latency = 100, DateTimeOffset? at = null) =>
        new(at ?? T0, run, "extractor", requested, served, input, output, 0, 0, latency, cost, "end_turn");

    // Recording

    [Fact]
    public async Task RecordDecisionAsync_ReviewFields_AreStored()
    {
        await new SqliteAuditLog(Cs).RecordDecisionAsync(Decision(invoice: " inv-1 ", total: new Money(1234.50m, "USD")));

        Assert.Equal("Vendor One", Scalar("SELECT vendor_name FROM decisions"));
        Assert.Equal(" inv-1 ", Scalar("SELECT invoice_number FROM decisions"));
        Assert.Equal("INV-1", Scalar("SELECT invoice_number_key FROM decisions"));
        Assert.Equal("1234.50", Scalar("SELECT total_amount FROM decisions"));
        Assert.Equal("USD", Scalar("SELECT total_currency FROM decisions"));
    }

    [Fact]
    public async Task RecordDecisionAsync_NullVendorNameInvoiceAndTotal_StoresNulls()
    {
        await new SqliteAuditLog(Cs).RecordDecisionAsync(new DecisionAudit(
            T0, "run", "f.pdf", null, null, null, null, DecisionOutcome.Escalated, [], 0m));

        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM decisions WHERE vendor_name IS NULL AND invoice_number IS NULL " +
            "AND invoice_number_key IS NULL AND total_amount IS NULL AND total_currency IS NULL"));
    }

    // ListDecisionsAsync

    [Fact]
    public async Task ListDecisionsAsync_NoRows_ReturnsEmpty() =>
        Assert.Empty(await new SqliteAuditLog(Cs).ListDecisionsAsync(null, 10));

    [Fact]
    public async Task ListDecisionsAsync_FullRow_RoundTripsEveryField()
    {
        var log = new SqliteAuditLog(Cs);
        var original = Decision(
            run: "r9", file: "a.pdf", outcome: DecisionOutcome.Escalated, total: new Money(0.10m + 0.20m, "GBP"),
            cost: 0.012207m, at: new DateTimeOffset(2026, 5, 6, 7, 8, 9, TimeSpan.FromHours(2)),
            reasons: [new DecisionReason(ReasonCode.UnknownPo, "no PO"), new DecisionReason(ReasonCode.SuspiciousText, "odd: \"x\"")]);
        await log.RecordDecisionAsync(original);

        var row = Assert.Single(await log.ListDecisionsAsync(null, 10));

        Assert.Equal(original.Timestamp.UtcDateTime, row.Timestamp.UtcDateTime);
        Assert.Equal(TimeSpan.Zero, row.Timestamp.Offset);
        Assert.Equal("r9", row.RunId);
        Assert.Equal("a.pdf", row.FileName);
        Assert.Equal("V1", row.VendorId);
        Assert.Equal("Vendor One", row.VendorName);
        Assert.Equal("INV-1", row.InvoiceNumber);
        Assert.Equal(new Money(0.30m, "GBP"), row.Total);
        Assert.Equal(DecisionOutcome.Escalated, row.Outcome);
        Assert.Equal(0.012207m, row.CostUsd);
        Assert.Equal(
            [(ReasonCode.UnknownPo, "no PO"), (ReasonCode.SuspiciousText, "odd: \"x\"")],
            row.Reasons.Select(r => (r.Code, r.Message)));
    }

    [Fact]
    public async Task ListDecisionsAsync_NullOptionalFields_ComeBackNull()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(new DecisionAudit(T0, "r", "f", null, null, null, null, DecisionOutcome.Escalated, [], 0m));

        var row = Assert.Single(await log.ListDecisionsAsync(null, 10));

        Assert.Null(row.VendorId);
        Assert.Null(row.VendorName);
        Assert.Null(row.InvoiceNumber);
        Assert.Null(row.Total);
        Assert.Empty(row.Reasons);
    }

    [Fact]
    public async Task ListDecisionsAsync_RawInvoiceNumberPadded_ReturnsItAsGiven()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(invoice: " inv-1 "));

        Assert.Equal(" inv-1 ", Assert.Single(await log.ListDecisionsAsync(null, 10)).InvoiceNumber);
    }

    [Fact]
    public async Task ListDecisionsAsync_ManyRows_NewestInsertedFirstEvenWithOlderTimestamp()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(file: "first", at: T0.AddDays(5)));
        await log.RecordDecisionAsync(Decision(file: "second", at: T0));
        await log.RecordDecisionAsync(Decision(file: "third", at: T0.AddDays(1)));

        var rows = await log.ListDecisionsAsync(null, 10);

        Assert.Equal(["third", "second", "first"], rows.Select(r => r.FileName));
    }

    [Fact]
    public async Task ListDecisionsAsync_LimitSmallerThanRows_ReturnsNewestLimit()
    {
        var log = new SqliteAuditLog(Cs);
        for (var i = 1; i <= 5; i++) await log.RecordDecisionAsync(Decision(file: $"f{i}"));

        var rows = await log.ListDecisionsAsync(null, 2);

        Assert.Equal(["f5", "f4"], rows.Select(r => r.FileName));
    }

    [Fact]
    public async Task ListDecisionsAsync_OutcomeFilter_ReturnsOnlyThatOutcome()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(file: "ok", outcome: DecisionOutcome.AutoApproved));
        await log.RecordDecisionAsync(Decision(file: "bad", outcome: DecisionOutcome.Escalated));
        await log.RecordDecisionAsync(Decision(file: "ok2", outcome: DecisionOutcome.AutoApproved));

        var rows = await log.ListDecisionsAsync(DecisionOutcome.Escalated, 10);

        Assert.Equal("bad", Assert.Single(rows).FileName);
    }

    [Fact]
    public async Task ListDecisionsAsync_OutcomeFilterWithLimit_AppliesLimitAfterFilter()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(file: "bad", outcome: DecisionOutcome.Escalated));
        await log.RecordDecisionAsync(Decision(file: "ok1"));
        await log.RecordDecisionAsync(Decision(file: "ok2"));

        var rows = await log.ListDecisionsAsync(DecisionOutcome.Escalated, 1);

        Assert.Equal("bad", Assert.Single(rows).FileName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ListDecisionsAsync_NonPositiveLimit_Throws(int limit) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new SqliteAuditLog(Cs).ListDecisionsAsync(null, limit));

    [Fact]
    public async Task ListDecisionsAsync_UnknownOutcomeStored_ThrowsNamingValue()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision());
        Exec("DROP TRIGGER decisions_no_update");
        Exec("UPDATE decisions SET outcome = 'Banana'");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => log.ListDecisionsAsync(null, 10));

        Assert.Contains("Banana", ex.Message);
    }

    [Fact]
    public async Task ListDecisionsAsync_NumericOutcomeStored_Throws()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision());
        Exec("DROP TRIGGER decisions_no_update");
        Exec("UPDATE decisions SET outcome = '99'");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => log.ListDecisionsAsync(null, 10));

        Assert.Contains("99", ex.Message);
    }

    [Fact]
    public async Task ListDecisionsAsync_UnknownReasonCodeStored_ThrowsNamingValue()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision());
        Exec("DROP TRIGGER decisions_no_update");
        Exec("UPDATE decisions SET reasons_json = '[{\"code\":\"Nope\",\"message\":\"m\"}]'");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => log.ListDecisionsAsync(null, 10));

        Assert.Contains("Nope", ex.Message);
    }

    // Upgrade of an existing database

    private void CreateOldDecisionsTableWithRow()
    {
        Exec("""
            CREATE TABLE decisions (
                id INTEGER PRIMARY KEY AUTOINCREMENT, timestamp_utc TEXT NOT NULL, run_id TEXT NOT NULL,
                file_name TEXT NOT NULL, vendor_id TEXT, invoice_number_key TEXT, outcome TEXT NOT NULL,
                reasons_json TEXT NOT NULL, cost_usd TEXT NOT NULL);
            INSERT INTO decisions (timestamp_utc, run_id, file_name, vendor_id, invoice_number_key, outcome, reasons_json, cost_usd)
            VALUES ('2025-12-01T10:00:00.0000000Z', 'old-run', 'old.pdf', 'V9', 'OLD-7', 'Escalated',
                    '[{"code":"UnknownPo","message":"no PO"}]', '0.5');
            """);
    }

    [Fact]
    public void Constructor_OldDecisionsTableWithRows_OpensAndAddsColumns()
    {
        CreateOldDecisionsTableWithRow();

        _ = new SqliteAuditLog(Cs);

        Assert.Equal(4L, Scalar("SELECT COUNT(*) FROM pragma_table_info('decisions') " +
            "WHERE name IN ('vendor_name','invoice_number','total_amount','total_currency')"));
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM decisions"));
    }

    [Fact]
    public async Task ListDecisionsAsync_OldRow_HasNullNameAndTotalAndKeyAsInvoiceNumber()
    {
        CreateOldDecisionsTableWithRow();

        var row = Assert.Single(await new SqliteAuditLog(Cs).ListDecisionsAsync(null, 10));

        Assert.Null(row.VendorName);
        Assert.Null(row.Total);
        Assert.Equal("OLD-7", row.InvoiceNumber);
        Assert.Equal("V9", row.VendorId);
        Assert.Equal("old.pdf", row.FileName);
        Assert.Equal(0.5m, row.CostUsd);
        Assert.Equal(DecisionOutcome.Escalated, row.Outcome);
        Assert.Equal(ReasonCode.UnknownPo, Assert.Single(row.Reasons).Code);
    }

    [Fact]
    public async Task ListDecisionsAsync_OldAndNewRows_NewComesFirst()
    {
        CreateOldDecisionsTableWithRow();
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(file: "new.pdf"));

        var rows = await log.ListDecisionsAsync(null, 10);

        Assert.Equal(["new.pdf", "old.pdf"], rows.Select(r => r.FileName));
    }

    [Fact]
    public async Task HasAutoApprovedAsync_OldApprovedRow_StillDetected()
    {
        CreateOldDecisionsTableWithRow();
        Exec("INSERT INTO decisions (timestamp_utc, run_id, file_name, vendor_id, invoice_number_key, outcome, reasons_json, cost_usd) " +
             "VALUES ('2025-12-01T10:00:00.0000000Z','r','f','V9','OLD-8','AutoApproved','[]','0')");

        Assert.True(await new SqliteAuditLog(Cs).HasAutoApprovedAsync("V9", "old-8"));
    }

    [Fact]
    public void Constructor_OpenedTwiceAfterUpgrade_IsIdempotent()
    {
        CreateOldDecisionsTableWithRow();
        _ = new SqliteAuditLog(Cs);

        _ = new SqliteAuditLog(Cs);

        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM pragma_table_info('decisions') WHERE name = 'vendor_name'"));
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM decisions"));
    }

    [Fact]
    public void Constructor_AfterUpgrade_CreatesRunIdIndexes()
    {
        CreateOldDecisionsTableWithRow();

        _ = new SqliteAuditLog(Cs);

        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'decisions_run'"));
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'model_calls_run'"));
    }

    [Fact]
    public void Constructor_AfterUpgrade_AppendOnlyTriggersStillRefuseEdits()
    {
        CreateOldDecisionsTableWithRow();
        _ = new SqliteAuditLog(Cs);

        // The old table was created without triggers, so the constructor must add them (DAT-4).
        Assert.Throws<SqliteException>(() => Exec("UPDATE decisions SET outcome = 'x'"));
        Assert.Throws<SqliteException>(() => Exec("DELETE FROM decisions"));
    }

    [Fact]
    public async Task Update_OnNewDecisionsRow_ThrowsAppendOnly()
    {
        await new SqliteAuditLog(Cs).RecordDecisionAsync(Decision());

        var ex = Assert.Throws<SqliteException>(() => Exec("UPDATE decisions SET vendor_name = 'x'"));

        Assert.Contains("append-only", ex.Message);
    }

    // ListRunCostsAsync

    [Fact]
    public async Task ListRunCostsAsync_NoCalls_ReturnsEmpty() =>
        Assert.Empty(await new SqliteAuditLog(Cs).ListRunCostsAsync(10));

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task ListRunCostsAsync_NonPositiveLimit_Throws(int limit) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new SqliteAuditLog(Cs).ListRunCostsAsync(limit));

    [Fact]
    public async Task ListRunCostsAsync_CostsOfOneRun_SumExactlyAsDecimal()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Call("r", 0.1m));
        await log.RecordModelCallAsync(Call("r", 0.2m));

        var run = Assert.Single(await log.ListRunCostsAsync(10));

        Assert.Equal(0.3m, run.CostUsd);
    }

    [Fact]
    public async Task ListRunCostsAsync_TwoCalls_SumsCallsTokensAndLatency()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Call("r", 1m, input: 10, output: 20, latency: 100));
        await log.RecordModelCallAsync(Call("r", 1m, input: 5, output: 7, latency: 250));

        var run = Assert.Single(await log.ListRunCostsAsync(10));

        Assert.Equal("r", run.RunId);
        Assert.Equal(2, run.Calls);
        Assert.Equal(15L, run.InputTokens);
        Assert.Equal(27L, run.OutputTokens);
        Assert.Equal(350L, run.LatencyMs);
    }

    [Fact]
    public async Task ListRunCostsAsync_SeveralRuns_NewestFirstByFirstCall()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Call("a", 1m));
        await log.RecordModelCallAsync(Call("b", 1m));
        await log.RecordModelCallAsync(Call("a", 1m)); // a continues after b started; b still newer

        var runs = await log.ListRunCostsAsync(10);

        Assert.Equal(["b", "a"], runs.Select(r => r.RunId));
        Assert.Equal(2, runs[1].Calls);
    }

    [Fact]
    public async Task ListRunCostsAsync_LimitSmallerThanRuns_ReturnsNewestRunsWithAllTheirCalls()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Call("a", 1m));
        await log.RecordModelCallAsync(Call("b", 1m));
        await log.RecordModelCallAsync(Call("b", 1m));
        await log.RecordModelCallAsync(Call("c", 1m));

        var runs = await log.ListRunCostsAsync(2);

        Assert.Equal(["c", "b"], runs.Select(r => r.RunId));
        Assert.Equal(2, runs[1].Calls);
    }

    [Fact]
    public async Task ListRunCostsAsync_StartedAt_IsEarliestCallInUtc()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Call("r", 1m, at: T0.AddMinutes(5)));
        await log.RecordModelCallAsync(Call("r", 1m, at: T0));

        var run = Assert.Single(await log.ListRunCostsAsync(10));

        Assert.Equal(T0, run.StartedAt);
        Assert.Equal(TimeSpan.Zero, run.StartedAt.Offset);
    }

    [Fact]
    public async Task ListRunCostsAsync_Models_AreDistinctInCallOrder()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Call("r", 1m, served: "m2"));
        await log.RecordModelCallAsync(Call("r", 1m, served: "m1"));
        await log.RecordModelCallAsync(Call("r", 1m, served: "m2"));

        var run = Assert.Single(await log.ListRunCostsAsync(10));

        Assert.Equal(["m2", "m1"], run.Models);
    }

    [Fact]
    public async Task ListRunCostsAsync_NullServedModel_FallsBackToRequestedModel()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Call("r", 0m, served: null, requested: "asked-for"));

        var run = Assert.Single(await log.ListRunCostsAsync(10));

        Assert.Equal(["asked-for"], run.Models);
    }

    [Fact]
    public async Task ListRunCostsAsync_RunWithDecision_CarriesFileNameAndOutcome()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Call("r", 1m));
        await log.RecordDecisionAsync(Decision(run: "r", file: "x.pdf", outcome: DecisionOutcome.Escalated));

        var run = Assert.Single(await log.ListRunCostsAsync(10));

        Assert.Equal("x.pdf", run.FileName);
        Assert.Equal(DecisionOutcome.Escalated, run.Outcome);
    }

    [Fact]
    public async Task ListRunCostsAsync_RunWithoutDecision_HasNullFileNameAndOutcome()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Call("r", 1m));
        await log.RecordDecisionAsync(Decision(run: "other"));

        var run = Assert.Single(await log.ListRunCostsAsync(10));

        Assert.Null(run.FileName);
        Assert.Null(run.Outcome);
    }

    [Fact]
    public async Task ListRunCostsAsync_DecisionWithoutModelCalls_IsNotListed()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(run: "cached"));

        Assert.Empty(await log.ListRunCostsAsync(10));
    }

    [Fact]
    public async Task ListRunCostsAsync_RunWithTwoDecisions_UsesFirstOne()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Call("r", 1m));
        await log.RecordDecisionAsync(Decision(run: "r", file: "first.pdf", outcome: DecisionOutcome.Escalated));
        await log.RecordDecisionAsync(Decision(run: "r", file: "second.pdf", outcome: DecisionOutcome.AutoApproved));

        var run = Assert.Single(await log.ListRunCostsAsync(10));

        Assert.Equal("first.pdf", run.FileName);
        Assert.Equal(DecisionOutcome.Escalated, run.Outcome);
    }

    [Fact]
    public async Task ListRunCostsAsync_UnknownOutcomeStored_ThrowsNamingValue()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Call("r", 1m));
        await log.RecordDecisionAsync(Decision(run: "r"));
        Exec("DROP TRIGGER decisions_no_update");
        Exec("UPDATE decisions SET outcome = 'Banana'");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => log.ListRunCostsAsync(10));

        Assert.Contains("Banana", ex.Message);
    }
}
