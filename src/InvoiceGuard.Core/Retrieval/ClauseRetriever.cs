using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;

namespace InvoiceGuard.Core.Retrieval;

/// <summary>Which searches feed the fusion. The pipeline uses <see cref="Hybrid"/>; the others exist for the evals.</summary>
public enum RetrievalMode { Keyword, Vector, Hybrid }

/// <summary>
/// Hybrid search over the knowledge index. Every query is searched by keywords (BM25) and by meaning (cosine on
/// embeddings), with the metadata filter applied inside the index, and all the ranked lists are merged with
/// <see cref="ReciprocalRankFusion"/>. Keywords catch exact terms such as an article name or "net 30"; vectors catch
/// the same idea in other words ("payable within thirty days"). All queries are embedded in one call.
/// </summary>
public sealed class ClauseRetriever(IKnowledgeIndex index, GuardedModelCaller caller, InvoiceGuardOptions options)
{
    public const string AgentName = "embed-query";

    private readonly RetrievalSettings _settings = options.Retrieval
        ?? throw new InvalidOperationException("Config 'Retrieval' is required for retrieval.");

    /// <summary>The fused candidates, best first, at most config <c>FusedCandidates</c>.</summary>
    public async Task<RetrievalResult> SearchAsync(InvoiceRun run, IReadOnlyList<string> queries, ClauseFilter filter,
        RetrievalMode mode = RetrievalMode.Hybrid, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(queries);
        ArgumentNullException.ThrowIfNull(filter);
        var searches = queries.Where(q => !string.IsNullOrWhiteSpace(q)).ToList();
        if (searches.Count == 0)
            return RetrievalResult.Found([]);

        var lists = new List<IReadOnlyList<ScoredClause>>();
        if (mode is RetrievalMode.Keyword or RetrievalMode.Hybrid)
        {
            foreach (var query in searches)
                lists.Add(await index.SearchKeywordsAsync(query, filter, _settings.KeywordCandidates, cancellationToken));
        }

        if (mode is RetrievalMode.Vector or RetrievalMode.Hybrid)
        {
            var request = new EmbeddingRequest(_settings.EmbeddingModel, searches, EmbeddingPurpose.Query,
                _settings.EmbeddingDimensions);
            var embedded = await caller.EmbedAsync(run, AgentName, request, cancellationToken);
            if (embedded.Vectors is not { } vectors || embedded.Call.Status != CallStatus.Completed)
                return RetrievalResult.Failed(embedded.Call.Status, embedded.Error ?? embedded.Call.Error!);
            foreach (var vector in vectors)
                lists.Add(await index.SearchVectorsAsync(vector, _settings.EmbeddingModel, filter,
                    _settings.VectorCandidates, cancellationToken));
        }

        return RetrievalResult.Found([.. ReciprocalRankFusion.Fuse(lists).Take(_settings.FusedCandidates)]);
    }
}

/// <summary>
/// The clauses a retrieval step returned, best first, or why it failed. A failed step has no clauses: the contract
/// check then does not run and the invoice is escalated (fail closed).
/// </summary>
/// <param name="FailedStatus">The status of the call that failed; null on success.</param>
public sealed record RetrievalResult(IReadOnlyList<ScoredClause> Clauses, CallStatus? FailedStatus, string? Error)
{
    public bool Succeeded => Error is null;

    public static RetrievalResult Found(IReadOnlyList<ScoredClause> clauses) => new(clauses, null, null);

    public static RetrievalResult Failed(CallStatus status, string error) => new([], status, error);
}
