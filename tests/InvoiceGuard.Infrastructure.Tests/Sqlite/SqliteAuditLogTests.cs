using System.Globalization;
using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Domain;
using InvoiceGuard.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;

namespace InvoiceGuard.Infrastructure.Tests.Sqlite;

public class SqliteAuditLogTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"ig-audit-{Guid.NewGuid():N}.db");
    private string Cs => $"Data Source={_path};Pooling=False";

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch { }
    }

    private static ModelCallAudit Entry(decimal cost, string? served = "m", string outcome = "end_turn") =>
        new(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "run", "extractor", "req", served,
            10, 20, 30, 40, 123, cost, outcome);

    private object? Scalar(string sql)
    {
        using var c = new SqliteConnection(Cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    [Fact]
    public void Constructor_NewDb_CreatesEmptyTable()
    {
        _ = new SqliteAuditLog(Cs);
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM model_calls"));
    }

    [Fact]
    public async Task Constructor_CalledTwiceOnSameDb_KeepsExistingRows()
    {
        await new SqliteAuditLog(Cs).RecordModelCallAsync(Entry(1m));
        _ = new SqliteAuditLog(Cs);
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM model_calls"));
    }

    [Fact]
    public async Task RecordModelCallAsync_DecimalCost_RoundTripsExactly()
    {
        await new SqliteAuditLog(Cs).RecordModelCallAsync(Entry(0.012207m));
        var stored = (string)Scalar("SELECT estimated_cost_usd FROM model_calls")!;
        Assert.Equal(0.012207m, decimal.Parse(stored, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task RecordModelCallAsync_AllFields_AreStored()
    {
        await new SqliteAuditLog(Cs).RecordModelCallAsync(Entry(1m));
        Assert.Equal("run", Scalar("SELECT run_id FROM model_calls"));
        Assert.Equal("extractor", Scalar("SELECT agent FROM model_calls"));
        Assert.Equal("req", Scalar("SELECT requested_model FROM model_calls"));
        Assert.Equal("m", Scalar("SELECT served_model FROM model_calls"));
        Assert.Equal(10L, Scalar("SELECT input_tokens FROM model_calls"));
        Assert.Equal(20L, Scalar("SELECT output_tokens FROM model_calls"));
        Assert.Equal(30L, Scalar("SELECT cache_creation_tokens FROM model_calls"));
        Assert.Equal(40L, Scalar("SELECT cache_read_tokens FROM model_calls"));
        Assert.Equal(123L, Scalar("SELECT latency_ms FROM model_calls"));
        Assert.Equal("end_turn", Scalar("SELECT outcome FROM model_calls"));
    }

    [Fact]
    public async Task RecordModelCallAsync_NullServedModel_StoresNull()
    {
        await new SqliteAuditLog(Cs).RecordModelCallAsync(Entry(0m, served: null, outcome: "api_error: X"));
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM model_calls WHERE served_model IS NULL"));
    }

    private void Exec(string sql)
    {
        using var c = new SqliteConnection(Cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private const string LegacyTableSql = """
        CREATE TABLE model_calls (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            timestamp_utc TEXT NOT NULL, run_id TEXT NOT NULL, agent TEXT NOT NULL,
            requested_model TEXT NOT NULL, served_model TEXT,
            input_tokens INTEGER NOT NULL, output_tokens INTEGER NOT NULL,
            cache_creation_tokens INTEGER NOT NULL, cache_read_tokens INTEGER NOT NULL,
            latency_ms INTEGER NOT NULL, estimated_cost_usd TEXT NOT NULL, outcome TEXT NOT NULL);
        """;

    [Fact]
    public async Task Update_OnModelCalls_ThrowsAppendOnlyAndLeavesRowUnchanged()
    {
        await new SqliteAuditLog(Cs).RecordModelCallAsync(Entry(1m));

        var ex = Assert.Throws<SqliteException>(() => Exec("UPDATE model_calls SET outcome = 'tampered'"));

        Assert.Contains("model_calls is append-only", ex.Message);
        Assert.Equal("end_turn", Scalar("SELECT outcome FROM model_calls"));
    }

    [Fact]
    public async Task Delete_OnModelCalls_ThrowsAppendOnlyAndKeepsRow()
    {
        await new SqliteAuditLog(Cs).RecordModelCallAsync(Entry(1m));

        var ex = Assert.Throws<SqliteException>(() => Exec("DELETE FROM model_calls"));

        Assert.Contains("model_calls is append-only", ex.Message);
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM model_calls"));
    }

    [Fact]
    public void Constructor_NewDb_CreatesBothTriggers()
    {
        _ = new SqliteAuditLog(Cs);
        Assert.Equal(2L, Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'model_calls'"));
    }

    [Fact]
    public void Constructor_CalledTwiceOnSameDb_DoesNotDuplicateTriggers()
    {
        _ = new SqliteAuditLog(Cs);
        _ = new SqliteAuditLog(Cs);
        Assert.Equal(2L, Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'model_calls'"));
    }

    [Fact]
    public async Task RecordModelCallAsync_AfterTriggersExist_StillInserts()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Entry(1m));
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM model_calls"));
    }

    [Fact]
    public void Constructor_LegacyDbWithoutTriggers_AddsTriggersAndKeepsRows()
    {
        Exec(LegacyTableSql);
        Exec("INSERT INTO model_calls (timestamp_utc, run_id, agent, requested_model, input_tokens, output_tokens, " +
             "cache_creation_tokens, cache_read_tokens, latency_ms, estimated_cost_usd, outcome) " +
             "VALUES ('t','r','a','m',1,2,3,4,5,'0.1','ok')");
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger'"));

        _ = new SqliteAuditLog(Cs);

        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM model_calls"));
        Assert.Throws<SqliteException>(() => Exec("UPDATE model_calls SET outcome = 'x'"));
        Assert.Throws<SqliteException>(() => Exec("DELETE FROM model_calls"));
    }

    [Fact]
    public async Task RecordModelCallAsync_TwoCalls_WritesTwoRows()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Entry(1m));
        await log.RecordModelCallAsync(Entry(2m));
        Assert.Equal(2L, Scalar("SELECT COUNT(*) FROM model_calls"));
    }

    // Decisions

    private static DecisionAudit Decision(string? vendor = "V1", string? invoice = "INV-1",
        DecisionOutcome outcome = DecisionOutcome.AutoApproved, params DecisionReason[] reasons) =>
        new(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "run", "inv.pdf", vendor, VendorName: "Vendor One",
            invoice, Total: new Money(121.00m, "EUR"), outcome, reasons, 0.0105m);

    [Fact]
    public async Task RecordDecisionAsync_Entry_StoresAllFields()
    {
        await new SqliteAuditLog(Cs).RecordDecisionAsync(
            Decision(invoice: " inv-1 ", outcome: DecisionOutcome.Escalated, reasons: new DecisionReason(ReasonCode.UnknownPo, "no PO")));

        Assert.Equal("run", Scalar("SELECT run_id FROM decisions"));
        Assert.Equal("inv.pdf", Scalar("SELECT file_name FROM decisions"));
        Assert.Equal("V1", Scalar("SELECT vendor_id FROM decisions"));
        Assert.Equal("INV-1", Scalar("SELECT invoice_number_key FROM decisions"));
        Assert.Equal("Escalated", Scalar("SELECT outcome FROM decisions"));
        Assert.Equal("0.0105", Scalar("SELECT cost_usd FROM decisions"));
        var reasons = (string)Scalar("SELECT reasons_json FROM decisions")!;
        Assert.Contains("UnknownPo", reasons);
        Assert.Contains("no PO", reasons);
    }

    [Fact]
    public async Task RecordDecisionAsync_NullVendorAndInvoiceNumber_StoresNulls()
    {
        await new SqliteAuditLog(Cs).RecordDecisionAsync(Decision(vendor: null, invoice: null));
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM decisions WHERE vendor_id IS NULL AND invoice_number_key IS NULL"));
    }

    [Fact]
    public async Task RecordDecisionAsync_TwoEntries_AppendsTwoRows()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision());
        await log.RecordDecisionAsync(Decision());
        Assert.Equal(2L, Scalar("SELECT COUNT(*) FROM decisions"));
    }

    [Fact]
    public async Task RecordDecisionAsync_NullEntry_Throws() =>
        await Assert.ThrowsAsync<ArgumentNullException>(() => new SqliteAuditLog(Cs).RecordDecisionAsync(null!));

    [Fact]
    public async Task Update_OnDecisions_ThrowsAppendOnlyAndLeavesRowUnchanged()
    {
        await new SqliteAuditLog(Cs).RecordDecisionAsync(Decision());

        var ex = Assert.Throws<SqliteException>(() => Exec("UPDATE decisions SET outcome = 'tampered'"));

        Assert.Contains("decisions is append-only", ex.Message);
        Assert.Equal("AutoApproved", Scalar("SELECT outcome FROM decisions"));
    }

    [Fact]
    public async Task Delete_OnDecisions_ThrowsAppendOnlyAndKeepsRow()
    {
        await new SqliteAuditLog(Cs).RecordDecisionAsync(Decision());

        var ex = Assert.Throws<SqliteException>(() => Exec("DELETE FROM decisions"));

        Assert.Contains("decisions is append-only", ex.Message);
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM decisions"));
    }

    [Fact]
    public async Task HasAutoApprovedAsync_EarlierApproval_IsTrue()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision());
        Assert.True(await log.HasAutoApprovedAsync("V1", "INV-1"));
    }

    [Fact]
    public async Task HasAutoApprovedAsync_NothingRecorded_IsFalse() =>
        Assert.False(await new SqliteAuditLog(Cs).HasAutoApprovedAsync("V1", "INV-1"));

    [Fact]
    public async Task HasAutoApprovedAsync_OnlyEscalatedBefore_IsFalse()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(outcome: DecisionOutcome.Escalated, reasons: new DecisionReason(ReasonCode.UnknownPo, "x")));
        Assert.False(await log.HasAutoApprovedAsync("V1", "INV-1"));
    }

    [Fact]
    public async Task HasAutoApprovedAsync_SameNumberOtherVendor_IsFalse()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(vendor: "V1"));
        Assert.False(await log.HasAutoApprovedAsync("V2", "INV-1"));
    }

    [Fact]
    public async Task HasAutoApprovedAsync_VendorIdDifferentCase_IsFalse()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(vendor: "V1"));
        Assert.False(await log.HasAutoApprovedAsync("v1", "INV-1"));
    }

    [Fact]
    public async Task HasAutoApprovedAsync_OtherInvoiceNumber_IsFalse()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(invoice: "INV-1"));
        Assert.False(await log.HasAutoApprovedAsync("V1", "INV-2"));
    }

    [Theory]
    [InlineData("inv-1")]
    [InlineData("  INV-1  ")]
    [InlineData(" Inv-1")]
    public async Task HasAutoApprovedAsync_NumberDiffersInCaseOrPadding_IsTrue(string asked)
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(invoice: "INV-1"));
        Assert.True(await log.HasAutoApprovedAsync("V1", asked));
    }

    [Fact]
    public async Task HasAutoApprovedAsync_StoredNumberPaddedAndLowerCase_IsTrue()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(invoice: " inv-1 "));
        Assert.True(await log.HasAutoApprovedAsync("V1", "INV-1"));
    }

    [Fact]
    public async Task HasAutoApprovedAsync_BlankInvoiceNumber_IsFalse()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordDecisionAsync(Decision(invoice: "  "));
        Assert.False(await log.HasAutoApprovedAsync("V1", "  "));
    }

    [Fact]
    public async Task HasAutoApprovedAsync_NullArguments_Throw()
    {
        var log = new SqliteAuditLog(Cs);
        await Assert.ThrowsAsync<ArgumentNullException>(() => log.HasAutoApprovedAsync(null!, "x"));
        await Assert.ThrowsAsync<ArgumentNullException>(() => log.HasAutoApprovedAsync("v", null!));
    }

    [Fact]
    public void Constructor_NewDb_CreatesBothDecisionTriggers()
    {
        _ = new SqliteAuditLog(Cs);
        Assert.Equal(2L, Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'decisions'"));
    }

    private static ModelCallAudit At(DateTimeOffset when, decimal cost) =>
        Entry(cost) with { Timestamp = when };

    [Fact]
    public async Task GetModelUsageSinceAsync_EmptyLog_ReturnsZero()
    {
        var usage = await new SqliteAuditLog(Cs).GetModelUsageSinceAsync(DateTimeOffset.MinValue.AddYears(1));

        Assert.Equal(new ModelUsage(0, 0m), usage);
    }

    [Fact]
    public async Task GetModelUsageSinceAsync_RowsBeforeAndAfter_CountsOnlyRowsAtOrAfterSince()
    {
        var log = new SqliteAuditLog(Cs);
        var since = new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero);
        await log.RecordModelCallAsync(At(since.AddTicks(-1), 100m));
        await log.RecordModelCallAsync(At(since, 0.1m));
        await log.RecordModelCallAsync(At(since.AddHours(5), 0.2m));

        var usage = await log.GetModelUsageSinceAsync(since);

        Assert.Equal(2, usage.Calls);
        Assert.Equal(0.3m, usage.CostUsd);
    }

    [Fact]
    public async Task GetModelUsageSinceAsync_ManySmallCosts_SumsExactlyAsDecimal()
    {
        var log = new SqliteAuditLog(Cs);
        var since = new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 10; i++)
            await log.RecordModelCallAsync(At(since.AddMinutes(i), 0.1m));

        var usage = await log.GetModelUsageSinceAsync(since);

        Assert.Equal(10, usage.Calls);
        Assert.Equal(1.0m, usage.CostUsd);
    }

    [Fact]
    public async Task GetModelUsageSinceAsync_SinceWithOffset_ComparesInUtc()
    {
        var log = new SqliteAuditLog(Cs);
        // 2026-05-10 02:00 at +02:00 is exactly 2026-05-10 00:00 UTC.
        await log.RecordModelCallAsync(At(new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero), 1m));
        await log.RecordModelCallAsync(At(new DateTimeOffset(2026, 5, 9, 23, 59, 59, TimeSpan.Zero), 1m));

        var usage = await log.GetModelUsageSinceAsync(new DateTimeOffset(2026, 5, 10, 2, 0, 0, TimeSpan.FromHours(2)));

        Assert.Equal(1, usage.Calls);
    }

    [Fact]
    public async Task GetModelUsageSinceAsync_FailedCallRowsWithZeroCost_AreCounted()
    {
        var log = new SqliteAuditLog(Cs);
        var since = new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero);
        await log.RecordModelCallAsync(At(since.AddHours(1), 0m) with { Outcome = "api_error: Other: x", ServedModel = null });

        var usage = await log.GetModelUsageSinceAsync(since);

        Assert.Equal(new ModelUsage(1, 0m), usage);
    }

    [Fact]
    public void Constructor_NewDb_CreatesModelCallsTimeIndex()
    {
        _ = new SqliteAuditLog(Cs);

        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'model_calls_time'"));
    }

    [Fact]
    public async Task Constructor_ExistingDbWithoutTimeIndex_AddsIndexAndKeepsRows()
    {
        await new SqliteAuditLog(Cs).RecordModelCallAsync(Entry(1m));
        using (var c = new SqliteConnection(Cs))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DROP INDEX model_calls_time";
            cmd.ExecuteNonQuery();
        }

        _ = new SqliteAuditLog(Cs);

        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM sqlite_master WHERE name = 'model_calls_time'"));
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM model_calls"));
    }
}
