using System.Globalization;
using Microsoft.Data.Sqlite;

namespace InvoiceGuard.Core.Audit;

/// <summary>One row per Claude call, written whether the call succeeded or not.</summary>
public sealed record ModelCallAudit(
    DateTimeOffset Timestamp,
    string RunId,
    string Agent,
    string RequestedModel,
    string? ServedModel,
    long InputTokens,
    long OutputTokens,
    long CacheCreationInputTokens,
    long CacheReadInputTokens,
    long LatencyMs,
    decimal EstimatedCostUsd,
    string Outcome);

public interface IAuditLog
{
    Task RecordModelCallAsync(ModelCallAudit entry, CancellationToken cancellationToken = default);
}

/// <summary>SQLite audit table. Money is stored as invariant-culture text so the decimal value round-trips exactly.</summary>
public sealed class SqliteAuditLog : IAuditLog
{
    private readonly string _connectionString;

    public SqliteAuditLog(string connectionString)
    {
        _connectionString = connectionString;
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS model_calls (
                id                    INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc         TEXT    NOT NULL,
                run_id                TEXT    NOT NULL,
                agent                 TEXT    NOT NULL,
                requested_model       TEXT    NOT NULL,
                served_model          TEXT,
                input_tokens          INTEGER NOT NULL,
                output_tokens         INTEGER NOT NULL,
                cache_creation_tokens INTEGER NOT NULL,
                cache_read_tokens     INTEGER NOT NULL,
                latency_ms            INTEGER NOT NULL,
                estimated_cost_usd    TEXT    NOT NULL,
                outcome               TEXT    NOT NULL
            );

            -- The audit log is append-only (DAT-4): the database itself refuses edits and deletes.
            CREATE TRIGGER IF NOT EXISTS model_calls_no_update BEFORE UPDATE ON model_calls
            BEGIN SELECT RAISE(ABORT, 'model_calls is append-only'); END;
            CREATE TRIGGER IF NOT EXISTS model_calls_no_delete BEFORE DELETE ON model_calls
            BEGIN SELECT RAISE(ABORT, 'model_calls is append-only'); END;
            """;
        command.ExecuteNonQuery();
    }

    public async Task RecordModelCallAsync(ModelCallAudit entry, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO model_calls (timestamp_utc, run_id, agent, requested_model, served_model,
                input_tokens, output_tokens, cache_creation_tokens, cache_read_tokens,
                latency_ms, estimated_cost_usd, outcome)
            VALUES ($ts, $run, $agent, $requested, $served, $in, $out, $cw, $cr, $latency, $cost, $outcome);
            """;
        command.Parameters.AddWithValue("$ts", entry.Timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$run", entry.RunId);
        command.Parameters.AddWithValue("$agent", entry.Agent);
        command.Parameters.AddWithValue("$requested", entry.RequestedModel);
        command.Parameters.AddWithValue("$served", (object?)entry.ServedModel ?? DBNull.Value);
        command.Parameters.AddWithValue("$in", entry.InputTokens);
        command.Parameters.AddWithValue("$out", entry.OutputTokens);
        command.Parameters.AddWithValue("$cw", entry.CacheCreationInputTokens);
        command.Parameters.AddWithValue("$cr", entry.CacheReadInputTokens);
        command.Parameters.AddWithValue("$latency", entry.LatencyMs);
        command.Parameters.AddWithValue("$cost", entry.EstimatedCostUsd.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$outcome", entry.Outcome);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
