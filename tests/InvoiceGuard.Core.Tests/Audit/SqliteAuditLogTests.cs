using System.Globalization;
using InvoiceGuard.Core.Audit;
using Microsoft.Data.Sqlite;

namespace InvoiceGuard.Core.Tests.Audit;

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

    [Fact]
    public async Task RecordModelCallAsync_TwoCalls_WritesTwoRows()
    {
        var log = new SqliteAuditLog(Cs);
        await log.RecordModelCallAsync(Entry(1m));
        await log.RecordModelCallAsync(Entry(2m));
        Assert.Equal(2L, Scalar("SELECT COUNT(*) FROM model_calls"));
    }
}
