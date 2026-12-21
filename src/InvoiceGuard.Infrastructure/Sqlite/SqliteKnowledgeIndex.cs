using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceGuard.Core.Retrieval;
using Microsoft.Data.Sqlite;

namespace InvoiceGuard.Infrastructure.Sqlite;

/// <summary>
/// The knowledge index on SQLite, in the same database file as the POs and the audit log. Keyword search is SQLite's
/// FTS5 with BM25 ranking. Vectors are stored as float32 blobs and compared by cosine in process: exact search, which
/// is fast enough for the few thousand clauses a contract library has; a vector extension (sqlite-vec) or a vector
/// database can replace it behind <see cref="IKnowledgeIndex"/> when that stops being true. The vendor and date filter
/// is applied in SQL, and once more on the mapped clauses, so another vendor's contract can't leak into a result.
/// </summary>
public sealed partial class SqliteKnowledgeIndex : IKnowledgeIndex
{
    private const string DateFormat = "yyyy-MM-dd";
    private const int MaxQueryTerms = 32;

    private static readonly HashSet<string> StopWords = new(
        ["a", "an", "and", "are", "as", "at", "be", "by", "for", "how", "in", "is", "may", "not", "of", "on", "or",
         "that", "the", "this", "to", "what", "with"], StringComparer.Ordinal);

    private readonly string _connectionString;

    public SqliteKnowledgeIndex(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS knowledge_documents (
                document_id     TEXT PRIMARY KEY,
                title           TEXT NOT NULL,
                kind            TEXT NOT NULL,
                vendor_id       TEXT,
                effective_from  TEXT,
                effective_to    TEXT,
                fingerprint     TEXT NOT NULL,
                embedding_model TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS knowledge_clauses (
                clause_id   TEXT    PRIMARY KEY,
                document_id TEXT    NOT NULL,
                ordinal     INTEGER NOT NULL,
                section     TEXT    NOT NULL,
                text        TEXT    NOT NULL,
                embedding   BLOB    NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_knowledge_clauses_document ON knowledge_clauses (document_id);
            CREATE VIRTUAL TABLE IF NOT EXISTS knowledge_clauses_fts USING fts5(
                clause_id UNINDEXED,
                search_text,
                tokenize = 'unicode61 remove_diacritics 2'
            );
            """;
        command.ExecuteNonQuery();
    }

    public async Task<IReadOnlyDictionary<string, string>> GetFingerprintsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT document_id, fingerprint FROM knowledge_documents;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var fingerprints = new Dictionary<string, string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
            fingerprints[reader.GetString(0)] = reader.GetString(1);
        return fingerprints;
    }

    public async Task ReplaceDocumentAsync(KnowledgeDocument document, string fingerprint, string embeddingModel,
        IReadOnlyList<EmbeddedClause> clauses, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        ArgumentException.ThrowIfNullOrWhiteSpace(embeddingModel);
        ArgumentNullException.ThrowIfNull(clauses);
        if (clauses.Any(c => !string.Equals(c.Clause.DocumentId, document.DocumentId, StringComparison.Ordinal)))
            throw new ArgumentException($"Every clause must belong to {document.DocumentId}.", nameof(clauses));

        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await DeleteAsync(connection, transaction, document.DocumentId, cancellationToken);
        await ExecuteAsync(connection, transaction, """
            INSERT INTO knowledge_documents
                (document_id, title, kind, vendor_id, effective_from, effective_to, fingerprint, embedding_model)
            VALUES ($id, $title, $kind, $vendor, $from, $to, $fingerprint, $model);
            """, cancellationToken,
            ("$id", document.DocumentId), ("$title", document.Title), ("$kind", document.Kind.ToString()),
            ("$vendor", document.VendorId), ("$from", FormatDate(document.EffectiveFrom)),
            ("$to", FormatDate(document.EffectiveTo)), ("$fingerprint", fingerprint), ("$model", embeddingModel));

        for (var i = 0; i < clauses.Count; i++)
        {
            var (clause, vector) = (clauses[i].Clause, clauses[i].Vector);
            await ExecuteAsync(connection, transaction, """
                INSERT INTO knowledge_clauses (clause_id, document_id, ordinal, section, text, embedding)
                VALUES ($id, $document, $ordinal, $section, $text, $embedding);
                INSERT INTO knowledge_clauses_fts (clause_id, search_text) VALUES ($id, $search);
                """, cancellationToken,
                ("$id", clause.ClauseId), ("$document", document.DocumentId), ("$ordinal", i),
                ("$section", clause.Section), ("$text", clause.Text), ("$embedding", ToBlob(vector)),
                ("$search", clause.SearchText));
        }
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task RemoveDocumentAsync(string documentId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await DeleteAsync(connection, transaction, documentId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ScoredClause>> SearchKeywordsAsync(string query, ClauseFilter filter, int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var match = ToFtsQuery(query);
        if (match is null)
            return [];

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {ClauseColumns}, bm25(knowledge_clauses_fts) AS rank
            FROM knowledge_clauses_fts f
            JOIN knowledge_clauses c ON c.clause_id = f.clause_id
            JOIN knowledge_documents d ON d.document_id = c.document_id
            WHERE knowledge_clauses_fts MATCH $match AND {FilterSql}
            ORDER BY rank, c.clause_id
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$match", match);
        command.Parameters.AddWithValue("$limit", limit);
        AddFilter(command, filter);
        var results = new List<ScoredClause>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            results.Add(new ScoredClause(ReadClause(reader), -reader.GetDouble(ClauseColumnCount)));
        return [.. results.Where(r => filter.Matches(r.Clause))];
    }

    public async Task<IReadOnlyList<ScoredClause>> SearchVectorsAsync(float[] vector, string embeddingModel,
        ClauseFilter filter, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vector);
        ArgumentException.ThrowIfNullOrWhiteSpace(embeddingModel);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {ClauseColumns}, c.embedding
            FROM knowledge_clauses c
            JOIN knowledge_documents d ON d.document_id = c.document_id
            WHERE d.embedding_model = $model AND {FilterSql};
            """;
        command.Parameters.AddWithValue("$model", embeddingModel);
        AddFilter(command, filter);
        var results = new List<ScoredClause>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var stored = FromBlob((byte[])reader.GetValue(ClauseColumnCount));
            if (Cosine(vector, stored) is { } similarity)
                results.Add(new ScoredClause(ReadClause(reader), similarity));
        }
        return [.. results
            .Where(r => filter.Matches(r.Clause))
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.Clause.ClauseId, StringComparer.Ordinal)
            .Take(limit)];
    }

    /// <summary>
    /// The words of a free-text query as an FTS5 expression: each term quoted (so no word is read as FTS syntax, such
    /// as NEAR or a column filter), joined with OR, so BM25 ranks clauses by how many and how rare the terms are.
    /// Null when no term is left.
    /// </summary>
    internal static string? ToFtsQuery(string query)
    {
        var terms = Word().Matches(query.ToLowerInvariant())
            .Select(m => m.Value)
            .Where(t => t.Length > 1 && !StopWords.Contains(t))
            .Distinct(StringComparer.Ordinal)
            .Take(MaxQueryTerms)
            .Select(t => $"\"{t}\"")
            .ToList();
        return terms.Count == 0 ? null : string.Join(" OR ", terms);
    }

    /// <summary>Cosine similarity, or null for vectors that can't be compared (different sizes, a zero vector).</summary>
    internal static double? Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length || a.Length == 0)
            return null;
        double dot = 0, normA = 0, normB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += (double)a[i] * b[i];
            normA += (double)a[i] * a[i];
            normB += (double)b[i] * b[i];
        }
        return normA == 0 || normB == 0 ? null : dot / (Math.Sqrt(normA) * Math.Sqrt(normB));
    }

    internal static byte[] ToBlob(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), vector[i]);
        return bytes;
    }

    internal static float[] FromBlob(byte[] bytes)
    {
        var vector = new float[bytes.Length / sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
            vector[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * sizeof(float)));
        return vector;
    }

    // The clause columns, read by ReadClause at these fixed ordinals (DAT-6); the query's own columns follow.
    private const string ClauseColumns =
        "c.clause_id, c.document_id, d.title, d.kind, d.vendor_id, d.effective_from, d.effective_to, c.section, c.text";

    private const int ClauseColumnCount = 9;

    private const string FilterSql = """
        (d.vendor_id IS NULL OR d.vendor_id = $vendor)
        AND ($asOf IS NULL OR ((d.effective_from IS NULL OR d.effective_from <= $asOf)
                           AND (d.effective_to IS NULL OR d.effective_to >= $asOf)))
        """;

    private static void AddFilter(SqliteCommand command, ClauseFilter filter)
    {
        command.Parameters.AddWithValue("$vendor", (object?)filter.VendorId ?? DBNull.Value);
        command.Parameters.AddWithValue("$asOf", (object?)FormatDate(filter.AsOf) ?? DBNull.Value);
    }

    private static Clause ReadClause(SqliteDataReader reader) => new(
        ClauseId: reader.GetString(0),
        DocumentId: reader.GetString(1),
        DocumentTitle: reader.GetString(2),
        Kind: Enum.Parse<KnowledgeKind>(reader.GetString(3)),
        VendorId: reader.IsDBNull(4) ? null : reader.GetString(4),
        EffectiveFrom: ParseDate(reader, 5),
        EffectiveTo: ParseDate(reader, 6),
        Section: reader.GetString(7),
        Text: reader.GetString(8));

    private static DateOnly? ParseDate(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal)
        ? null
        : DateOnly.ParseExact(reader.GetString(ordinal), DateFormat, CultureInfo.InvariantCulture);

    private static string? FormatDate(DateOnly? date) => date?.ToString(DateFormat, CultureInfo.InvariantCulture);

    private static async Task DeleteAsync(SqliteConnection connection, SqliteTransaction transaction, string documentId,
        CancellationToken cancellationToken) =>
        await ExecuteAsync(connection, transaction, """
            DELETE FROM knowledge_clauses_fts
            WHERE clause_id IN (SELECT clause_id FROM knowledge_clauses WHERE document_id = $id);
            DELETE FROM knowledge_clauses WHERE document_id = $id;
            DELETE FROM knowledge_documents WHERE document_id = $id;
            """, cancellationToken, ("$id", documentId));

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

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();
}
