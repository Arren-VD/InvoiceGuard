using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace InvoiceGuard.Core.Audit;

/// <summary>One row per model call, written whether the call succeeded or not.</summary>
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

/// <summary>One row per decision. <see cref="VendorId"/> is from the PO database, so it is null for an unknown vendor.</summary>
public sealed record DecisionAudit(
    DateTimeOffset Timestamp,
    string RunId,
    string FileName,
    string? VendorId,
    string? InvoiceNumber,
    DecisionOutcome Outcome,
    IReadOnlyList<DecisionReason> Reasons,
    decimal CostUsd);

public interface IAuditLog
{
    Task RecordModelCallAsync(ModelCallAudit entry, CancellationToken cancellationToken = default);

    Task RecordDecisionAsync(DecisionAudit entry, CancellationToken cancellationToken = default);

    /// <summary>True if this vendor's invoice with this number was auto-approved before (duplicate check).</summary>
    Task<bool> HasAutoApprovedAsync(string vendorId, string invoiceNumber, CancellationToken cancellationToken = default);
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

            CREATE TABLE IF NOT EXISTS decisions (
                id                 INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc      TEXT    NOT NULL,
                run_id             TEXT    NOT NULL,
                file_name          TEXT    NOT NULL,
                vendor_id          TEXT,
                invoice_number_key TEXT,
                outcome            TEXT    NOT NULL,
                reasons_json       TEXT    NOT NULL,
                cost_usd           TEXT    NOT NULL
            );
            CREATE INDEX IF NOT EXISTS decisions_vendor_invoice ON decisions (vendor_id, invoice_number_key);
            CREATE TRIGGER IF NOT EXISTS decisions_no_update BEFORE UPDATE ON decisions
            BEGIN SELECT RAISE(ABORT, 'decisions is append-only'); END;
            CREATE TRIGGER IF NOT EXISTS decisions_no_delete BEFORE DELETE ON decisions
            BEGIN SELECT RAISE(ABORT, 'decisions is append-only'); END;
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

    public async Task RecordDecisionAsync(DecisionAudit entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO decisions (timestamp_utc, run_id, file_name, vendor_id, invoice_number_key,
                outcome, reasons_json, cost_usd)
            VALUES ($ts, $run, $file, $vendor, $invoice, $outcome, $reasons, $cost);
            """;
        command.Parameters.AddWithValue("$ts", entry.Timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$run", entry.RunId);
        command.Parameters.AddWithValue("$file", entry.FileName);
        command.Parameters.AddWithValue("$vendor", (object?)entry.VendorId ?? DBNull.Value);
        command.Parameters.AddWithValue("$invoice", (object?)InvoiceNumberKey(entry.InvoiceNumber) ?? DBNull.Value);
        command.Parameters.AddWithValue("$outcome", entry.Outcome.ToString());
        command.Parameters.AddWithValue("$reasons", JsonSerializer.Serialize(
            entry.Reasons.Select(r => new { code = r.Code.ToString(), message = r.Message })));
        command.Parameters.AddWithValue("$cost", entry.CostUsd.ToString(CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> HasAutoApprovedAsync(
        string vendorId, string invoiceNumber, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vendorId);
        ArgumentNullException.ThrowIfNull(invoiceNumber);
        // A blank invoice number can't identify a duplicate (and is already a DocumentProblem).
        if (InvoiceNumberKey(invoiceNumber) is not { } invoiceKey)
            return false;
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT EXISTS (SELECT 1 FROM decisions
                WHERE vendor_id = $vendor AND invoice_number_key = $invoice AND outcome = $approved);
            """;
        command.Parameters.AddWithValue("$vendor", vendorId);
        command.Parameters.AddWithValue("$invoice", invoiceKey);
        command.Parameters.AddWithValue("$approved", nameof(DecisionOutcome.AutoApproved));
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) != 0;
    }

    /// <summary>Invoice numbers compare trimmed and upper-cased, so "inv-1 " and "INV-1" are the same invoice.</summary>
    internal static string? InvoiceNumberKey(string? invoiceNumber) =>
        string.IsNullOrWhiteSpace(invoiceNumber) ? null : invoiceNumber.Trim().ToUpperInvariant();
}
