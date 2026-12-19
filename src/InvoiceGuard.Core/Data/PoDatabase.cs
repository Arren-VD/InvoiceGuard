using System.Globalization;
using Microsoft.Data.Sqlite;

namespace InvoiceGuard.Core.Data;

/// <summary>Reference data the policy engine checks an invoice against: POs, vendors and approval limits.</summary>
public interface IPoDatabase
{
    Task<PurchaseOrder?> FindPurchaseOrderAsync(string poNumber, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds a vendor by VAT id when one is given and known, otherwise by exact name (case-insensitive). The caller
    /// still compares the VAT ids: a name match with a different VAT id is not the same vendor.
    /// </summary>
    Task<Vendor?> FindVendorAsync(string? vatId, string? name, CancellationToken cancellationToken = default);

    /// <summary>The largest invoice total that may be auto-approved in this currency, or null if none is set.</summary>
    Task<Money?> GetAutoApproveLimitAsync(string currency, CancellationToken cancellationToken = default);
}

/// <summary>Demo or test data for <see cref="SqlitePoDatabase.SeedAsync"/>. Synthetic only (SEC-7).</summary>
public sealed record PoSeedData(
    IReadOnlyList<Vendor> Vendors,
    IReadOnlyList<PurchaseOrder> PurchaseOrders,
    IReadOnlyList<Money> AutoApproveLimits);

/// <summary>
/// SQLite store for POs, vendors and approval limits. Money is stored as invariant-culture text (MON-6).
/// Identifiers compare ordinally: PO numbers trimmed, VAT ids without spaces or punctuation.
/// </summary>
public sealed class SqlitePoDatabase : IPoDatabase
{
    private readonly string _connectionString;

    public SqlitePoDatabase(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS vendors (
                vendor_id     TEXT    PRIMARY KEY,
                name          TEXT    NOT NULL,
                vat_id        TEXT,
                vat_id_key    TEXT,
                contact_email TEXT,
                is_approved   INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS purchase_orders (
                po_number      TEXT PRIMARY KEY,
                vendor_id      TEXT NOT NULL,
                currency       TEXT NOT NULL,
                approved_total TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS purchase_order_lines (
                po_number   TEXT    NOT NULL,
                line_no     INTEGER NOT NULL,
                description TEXT    NOT NULL,
                quantity    TEXT    NOT NULL,
                unit_price  TEXT    NOT NULL,
                PRIMARY KEY (po_number, line_no)
            );
            CREATE TABLE IF NOT EXISTS approval_limits (
                currency           TEXT PRIMARY KEY,
                max_auto_approve   TEXT NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>Normalises a VAT id for comparison: letters and digits only, upper case.</summary>
    public static string? VatKey(string? vatId)
    {
        if (string.IsNullOrWhiteSpace(vatId)) return null;
        var key = new string([.. vatId.Where(char.IsAsciiLetterOrDigit)]).ToUpperInvariant();
        return key.Length == 0 ? null : key;
    }

    public async Task<PurchaseOrder?> FindPurchaseOrderAsync(string poNumber, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(poNumber);
        await using var connection = await OpenAsync(cancellationToken);

        string vendorId, currency;
        decimal approvedTotal;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT vendor_id, currency, approved_total FROM purchase_orders WHERE po_number = $po;";
            command.Parameters.AddWithValue("$po", poNumber.Trim());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            vendorId = reader.GetString(0);
            currency = reader.GetString(1);
            approvedTotal = ParseDecimal(reader.GetString(2));
        }

        var lines = new List<PurchaseOrderLine>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT description, quantity, unit_price FROM purchase_order_lines
                WHERE po_number = $po ORDER BY line_no;
                """;
            command.Parameters.AddWithValue("$po", poNumber.Trim());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                lines.Add(new PurchaseOrderLine(reader.GetString(0), ParseDecimal(reader.GetString(1)),
                    new Money(ParseDecimal(reader.GetString(2)), currency)));
        }

        return new PurchaseOrder(poNumber.Trim(), vendorId, currency, lines, new Money(approvedTotal, currency));
    }

    public async Task<Vendor?> FindVendorAsync(string? vatId, string? name, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var key = VatKey(vatId);
        if (key is not null)
        {
            var byVat = await QueryVendorAsync(connection, "vat_id_key = $value", key, cancellationToken);
            if (byVat is not null) return byVat;
        }

        if (string.IsNullOrWhiteSpace(name)) return null;
        // SQLite's NOCASE only folds ASCII, which is what an ordinal-ignore-case match on vendor names needs here.
        return await QueryVendorAsync(connection, "name = $value COLLATE NOCASE", name.Trim(), cancellationToken);
    }

    public async Task<Money?> GetAutoApproveLimitAsync(string currency, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currency);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT max_auto_approve FROM approval_limits WHERE currency = $currency;";
        command.Parameters.AddWithValue("$currency", currency);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string text ? new Money(ParseDecimal(text), currency) : null;
    }

    /// <summary>Inserts or replaces the given rows in one transaction (DAT-3). Reference data, not the audit log.</summary>
    public async Task SeedAsync(PoSeedData data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        foreach (var vendor in data.Vendors)
        {
            await ExecuteAsync(connection, transaction, """
                INSERT OR REPLACE INTO vendors (vendor_id, name, vat_id, vat_id_key, contact_email, is_approved)
                VALUES ($id, $name, $vat, $vatKey, $email, $approved);
                """, cancellationToken,
                ("$id", vendor.VendorId), ("$name", vendor.Name), ("$vat", vendor.VatId),
                ("$vatKey", VatKey(vendor.VatId)), ("$email", vendor.ContactEmail), ("$approved", vendor.IsApproved ? 1 : 0));
        }

        foreach (var po in data.PurchaseOrders)
        {
            await ExecuteAsync(connection, transaction, """
                INSERT OR REPLACE INTO purchase_orders (po_number, vendor_id, currency, approved_total)
                VALUES ($po, $vendor, $currency, $total);
                """, cancellationToken,
                ("$po", po.PoNumber), ("$vendor", po.VendorId), ("$currency", po.Currency),
                ("$total", Format(po.ApprovedTotal.Amount)));
            await ExecuteAsync(connection, transaction, "DELETE FROM purchase_order_lines WHERE po_number = $po;",
                cancellationToken, ("$po", po.PoNumber));
            for (var i = 0; i < po.Lines.Count; i++)
            {
                var line = po.Lines[i];
                await ExecuteAsync(connection, transaction, """
                    INSERT INTO purchase_order_lines (po_number, line_no, description, quantity, unit_price)
                    VALUES ($po, $no, $description, $quantity, $price);
                    """, cancellationToken,
                    ("$po", po.PoNumber), ("$no", i + 1), ("$description", line.Description),
                    ("$quantity", Format(line.Quantity)), ("$price", Format(line.UnitPrice.Amount)));
            }
        }

        foreach (var limit in data.AutoApproveLimits)
        {
            await ExecuteAsync(connection, transaction,
                "INSERT OR REPLACE INTO approval_limits (currency, max_auto_approve) VALUES ($currency, $max);",
                cancellationToken, ("$currency", limit.Currency), ("$max", Format(limit.Amount)));
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static async Task<Vendor?> QueryVendorAsync(
        SqliteConnection connection, string where, string value, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        // `where` is one of two constant clauses above; the value is always a parameter (DAT-1).
        command.CommandText =
            $"SELECT vendor_id, name, vat_id, contact_email, is_approved FROM vendors WHERE {where} ORDER BY vendor_id LIMIT 1;";
        command.Parameters.AddWithValue("$value", value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new Vendor(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetInt64(4) != 0);
    }

    private static async Task ExecuteAsync(SqliteConnection connection, SqliteTransaction transaction, string sql,
        CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string Format(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static decimal ParseDecimal(string text) =>
        decimal.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
}
