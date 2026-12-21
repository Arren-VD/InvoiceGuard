using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Domain;
using Microsoft.Data.Sqlite;

namespace InvoiceGuard.Infrastructure.Sqlite;

/// <summary>
/// SQLite audit tables: the write side (<see cref="IAuditLog"/>) and the read side for review screens
/// (<see cref="IAuditQueries"/>). Money is stored as invariant-culture text so the decimal value round-trips exactly.
/// </summary>
public sealed class SqliteAuditLog : IAuditLog, IAuditQueries
{
    private readonly string _connectionString;

    public SqliteAuditLog(string connectionString)
    {
        _connectionString = connectionString;
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        CreateSchema(connection);
        AddReviewColumns(connection);
        AddUsageIndex(connection);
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
        command.Parameters.AddWithValue("$ts", FormatTimestamp(entry.Timestamp));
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
            INSERT INTO decisions (timestamp_utc, run_id, file_name, vendor_id, vendor_name, invoice_number,
                invoice_number_key, total_amount, total_currency, outcome, reasons_json, cost_usd)
            VALUES ($ts, $run, $file, $vendor, $vendorName, $invoice, $invoiceKey, $total, $totalCurrency,
                $outcome, $reasons, $cost);
            """;
        command.Parameters.AddWithValue("$ts", FormatTimestamp(entry.Timestamp));
        command.Parameters.AddWithValue("$run", entry.RunId);
        command.Parameters.AddWithValue("$file", entry.FileName);
        command.Parameters.AddWithValue("$vendor", (object?)entry.VendorId ?? DBNull.Value);
        command.Parameters.AddWithValue("$vendorName", (object?)entry.VendorName ?? DBNull.Value);
        command.Parameters.AddWithValue("$invoice", (object?)entry.InvoiceNumber ?? DBNull.Value);
        command.Parameters.AddWithValue("$invoiceKey", (object?)InvoiceNumberKey(entry.InvoiceNumber) ?? DBNull.Value);
        command.Parameters.AddWithValue("$total",
            (object?)entry.Total?.Amount.ToString(CultureInfo.InvariantCulture) ?? DBNull.Value);
        command.Parameters.AddWithValue("$totalCurrency", (object?)entry.Total?.Currency ?? DBNull.Value);
        command.Parameters.AddWithValue("$outcome", entry.Outcome.ToString());
        command.Parameters.AddWithValue("$reasons", JsonSerializer.Serialize(
            entry.Reasons.Select(r => new StoredReason(r.Code.ToString(), r.Message))));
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

    public async Task<ModelUsage> GetModelUsageSinceAsync(DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        // Timestamps are fixed-width ISO 8601 UTC text, so text order is time order. Costs are summed as decimal
        // here, not by SQLite as a floating-point number (MON-6).
        command.CommandText = "SELECT estimated_cost_usd FROM model_calls WHERE timestamp_utc >= $since;";
        command.Parameters.AddWithValue("$since", FormatTimestamp(since));

        var calls = 0;
        var cost = 0m;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            calls++;
            cost += ParseDecimal(reader.GetString(0));
        }

        return new ModelUsage(calls, cost);
    }

    public async Task<IReadOnlyList<DecisionAudit>> ListDecisionsAsync(
        DecisionOutcome? outcome, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        // Rows written before the review columns existed have no raw invoice number; their key is the next best.
        command.CommandText = """
            SELECT timestamp_utc, run_id, file_name, vendor_id, vendor_name,
                   COALESCE(invoice_number, invoice_number_key), total_amount, total_currency,
                   outcome, reasons_json, cost_usd
            FROM decisions
            WHERE $outcome IS NULL OR outcome = $outcome
            ORDER BY id DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$outcome", (object?)outcome?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", limit);

        var decisions = new List<DecisionAudit>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            decisions.Add(new DecisionAudit(
                Timestamp: ParseTimestamp(reader.GetString(0)),
                RunId: reader.GetString(1),
                FileName: reader.GetString(2),
                VendorId: NullableString(reader, 3),
                VendorName: NullableString(reader, 4),
                InvoiceNumber: NullableString(reader, 5),
                Total: NullableString(reader, 6) is { } amount && NullableString(reader, 7) is { } currency
                    ? new Money(ParseDecimal(amount), currency)
                    : null,
                Outcome: ParseOutcome(reader.GetString(8)),
                Reasons: ParseReasons(reader.GetString(9)),
                CostUsd: ParseDecimal(reader.GetString(10))));
        }

        return decisions;
    }

    public async Task<IReadOnlyList<RunCostSummary>> ListRunCostsAsync(
        int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        // One row per call of the latest runs. Costs are text, so they are summed here as decimal, not by SQLite as
        // a floating-point number (MON-6).
        command.CommandText = """
            WITH recent AS (
                SELECT run_id, MIN(id) AS first_id, MIN(timestamp_utc) AS started_utc
                FROM model_calls GROUP BY run_id ORDER BY first_id DESC LIMIT $limit)
            SELECT r.run_id, r.started_utc,
                   (SELECT d.file_name FROM decisions d WHERE d.run_id = r.run_id ORDER BY d.id LIMIT 1),
                   (SELECT d.outcome FROM decisions d WHERE d.run_id = r.run_id ORDER BY d.id LIMIT 1),
                   COALESCE(c.served_model, c.requested_model), c.input_tokens, c.output_tokens, c.latency_ms,
                   c.estimated_cost_usd
            FROM recent r JOIN model_calls c ON c.run_id = r.run_id
            ORDER BY r.first_id DESC, c.id;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var runs = new List<RunCostSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        RunCostSummary? current = null;
        while (await reader.ReadAsync(cancellationToken))
        {
            var runId = reader.GetString(0);
            if (current is null || !string.Equals(current.RunId, runId, StringComparison.Ordinal))
            {
                if (current is not null) runs.Add(current);
                current = new RunCostSummary(runId, ParseTimestamp(reader.GetString(1)), NullableString(reader, 2),
                    NullableString(reader, 3) is { } outcome ? ParseOutcome(outcome) : null, [], 0, 0, 0, 0, 0m);
            }

            var model = reader.GetString(4);
            current = current with
            {
                Models = current.Models.Contains(model, StringComparer.Ordinal) ? current.Models : [.. current.Models, model],
                Calls = current.Calls + 1,
                InputTokens = current.InputTokens + reader.GetInt64(5),
                OutputTokens = current.OutputTokens + reader.GetInt64(6),
                LatencyMs = current.LatencyMs + reader.GetInt64(7),
                CostUsd = current.CostUsd + ParseDecimal(reader.GetString(8)),
            };
        }

        if (current is not null) runs.Add(current);
        return runs;
    }

    /// <summary>Invoice numbers compare trimmed and upper-cased, so "inv-1 " and "INV-1" are the same invoice.</summary>
    internal static string? InvoiceNumberKey(string? invoiceNumber) =>
        string.IsNullOrWhiteSpace(invoiceNumber) ? null : invoiceNumber.Trim().ToUpperInvariant();

    /// <summary>The original schema. It never changes once shipped; later changes are steps after it (DAT-2).</summary>
    private static void CreateSchema(SqliteConnection connection)
    {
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

    /// <summary>
    /// Step 2 (2026-12-21), for the review queue: the extracted vendor name, raw invoice number and total on each
    /// decision, and run_id indexes for the cost report. Rows from before the step keep NULL in the new columns.
    /// </summary>
    private static void AddReviewColumns(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        using var check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = "SELECT COUNT(*) FROM pragma_table_info('decisions') WHERE name = 'vendor_name';";
        if (Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            using var alter = connection.CreateCommand();
            alter.Transaction = transaction;
            alter.CommandText = """
                ALTER TABLE decisions ADD COLUMN vendor_name TEXT;
                ALTER TABLE decisions ADD COLUMN invoice_number TEXT;
                ALTER TABLE decisions ADD COLUMN total_amount TEXT;
                ALTER TABLE decisions ADD COLUMN total_currency TEXT;
                """;
            alter.ExecuteNonQuery();
        }

        using var indexes = connection.CreateCommand();
        indexes.Transaction = transaction;
        indexes.CommandText = """
            CREATE INDEX IF NOT EXISTS model_calls_run ON model_calls (run_id);
            CREATE INDEX IF NOT EXISTS decisions_run ON decisions (run_id);
            """;
        indexes.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>Step 3 (2026-12-21), for the daily limits: an index to count today's model calls quickly.</summary>
    private static void AddUsageIndex(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE INDEX IF NOT EXISTS model_calls_time ON model_calls (timestamp_utc);";
        command.ExecuteNonQuery();
    }

    private static string FormatTimestamp(DateTimeOffset timestamp) =>
        timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static decimal ParseDecimal(string value) =>
        decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);

    private static string? NullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static DecisionOutcome ParseOutcome(string value) =>
        Enum.TryParse<DecisionOutcome>(value, ignoreCase: false, out var outcome) && Enum.IsDefined(outcome)
            ? outcome
            : throw new InvalidOperationException($"The audit log holds an unknown decision outcome '{value}'.");

    private static IReadOnlyList<DecisionReason> ParseReasons(string json) =>
        (JsonSerializer.Deserialize<List<StoredReason>>(json) ?? [])
        .Select(r => new DecisionReason(
            Enum.TryParse<ReasonCode>(r.Code, ignoreCase: false, out var code) && Enum.IsDefined(code)
                ? code
                : throw new InvalidOperationException($"The audit log holds an unknown reason code '{r.Code}'."),
            r.Message))
        .ToList();

    /// <summary>The stored JSON shape of a reason, {"code": ..., "message": ...}, as the first schema wrote it.</summary>
    private sealed record StoredReason(
        [property: JsonPropertyName("code")] string Code,
        [property: JsonPropertyName("message")] string Message);
}
