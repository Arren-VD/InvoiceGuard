using InvoiceGuard.Core.Retrieval;

namespace InvoiceGuard.Core.Tests.Fixtures;

/// <summary>
/// In-memory IKnowledgeIndex. Searches return the lists the test sets (after applying the filter), and record what
/// they were asked.
/// </summary>
public sealed class InMemoryKnowledgeIndex : IKnowledgeIndex
{
    public Dictionary<string, string> Fingerprints { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, IReadOnlyList<EmbeddedClause>> Clauses { get; } = new(StringComparer.Ordinal);
    public List<string> Removed { get; } = [];
    public List<(string DocumentId, string Fingerprint, string Model, int ClauseCount)> Replaced { get; } = [];

    /// <summary>Keyword results per query; a query that is not listed returns nothing.</summary>
    public Dictionary<string, IReadOnlyList<ScoredClause>> KeywordResults { get; } = new(StringComparer.Ordinal);

    /// <summary>Vector results per first vector value (vectors in tests are built with a distinct first value).</summary>
    public Dictionary<float, IReadOnlyList<ScoredClause>> VectorResults { get; } = [];

    public List<(string Query, ClauseFilter Filter, int Limit)> KeywordSearches { get; } = [];
    public List<(float[] Vector, string Model, ClauseFilter Filter, int Limit)> VectorSearches { get; } = [];

    public Task<IReadOnlyDictionary<string, string>> GetFingerprintsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(Fingerprints, StringComparer.Ordinal));

    public Task ReplaceDocumentAsync(KnowledgeDocument document, string fingerprint, string embeddingModel,
        IReadOnlyList<EmbeddedClause> clauses, CancellationToken cancellationToken = default)
    {
        Fingerprints[document.DocumentId] = fingerprint;
        Clauses[document.DocumentId] = clauses;
        Replaced.Add((document.DocumentId, fingerprint, embeddingModel, clauses.Count));
        return Task.CompletedTask;
    }

    public Task RemoveDocumentAsync(string documentId, CancellationToken cancellationToken = default)
    {
        Fingerprints.Remove(documentId);
        Clauses.Remove(documentId);
        Removed.Add(documentId);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ScoredClause>> SearchKeywordsAsync(string query, ClauseFilter filter, int limit,
        CancellationToken cancellationToken = default)
    {
        KeywordSearches.Add((query, filter, limit));
        IReadOnlyList<ScoredClause> found = KeywordResults.TryGetValue(query, out var list) ? list : [];
        return Task.FromResult<IReadOnlyList<ScoredClause>>([.. found.Where(s => filter.Matches(s.Clause)).Take(limit)]);
    }

    public Task<IReadOnlyList<ScoredClause>> SearchVectorsAsync(float[] vector, string embeddingModel,
        ClauseFilter filter, int limit, CancellationToken cancellationToken = default)
    {
        VectorSearches.Add((vector, embeddingModel, filter, limit));
        IReadOnlyList<ScoredClause> found = VectorResults.TryGetValue(vector[0], out var list) ? list : [];
        return Task.FromResult<IReadOnlyList<ScoredClause>>([.. found.Where(s => filter.Matches(s.Clause)).Take(limit)]);
    }
}
