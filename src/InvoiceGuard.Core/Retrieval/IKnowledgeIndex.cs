namespace InvoiceGuard.Core.Retrieval;

/// <summary>
/// The store behind retrieval: clauses with their vectors, a keyword index and document fingerprints. Implemented in
/// <c>InvoiceGuard.Infrastructure</c> on SQLite (FTS5 for keywords, vectors as blobs compared in process). Both
/// searches apply the <see cref="ClauseFilter"/> before ranking, so a clause another vendor may not see never comes
/// back, however well it matches.
/// </summary>
public interface IKnowledgeIndex
{
    /// <summary>Every indexed document's id with the fingerprint it was indexed under.</summary>
    Task<IReadOnlyDictionary<string, string>> GetFingerprintsAsync(CancellationToken cancellationToken = default);

    /// <summary>Replaces a document's clauses in one transaction, so a search never sees half of an update.</summary>
    Task ReplaceDocumentAsync(KnowledgeDocument document, string fingerprint, string embeddingModel,
        IReadOnlyList<EmbeddedClause> clauses, CancellationToken cancellationToken = default);

    Task RemoveDocumentAsync(string documentId, CancellationToken cancellationToken = default);

    /// <summary>The best keyword (BM25) matches for <paramref name="query"/>, best first.</summary>
    Task<IReadOnlyList<ScoredClause>> SearchKeywordsAsync(string query, ClauseFilter filter, int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The clauses most similar (cosine) to <paramref name="vector"/>, best first. Only clauses embedded with
    /// <paramref name="embeddingModel"/> are compared: vectors from different models don't share a space.
    /// </summary>
    Task<IReadOnlyList<ScoredClause>> SearchVectorsAsync(float[] vector, string embeddingModel, ClauseFilter filter,
        int limit, CancellationToken cancellationToken = default);
}

/// <summary>A clause and its embedding, ready to be indexed.</summary>
public sealed record EmbeddedClause(Clause Clause, float[] Vector);
