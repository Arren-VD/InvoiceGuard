using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Evals.Scoring;

namespace InvoiceGuard.Evals;

/// <summary>
/// Runs every labelled query through each retrieval mode and scores it: keyword only, vector only, hybrid (both, fused)
/// and hybrid with the model reranker, which is what the contract check uses. Comparing the four shows what each step
/// adds. Each query is its own run, so one query can't use up another's cost cap.
/// </summary>
internal sealed class RetrievalEval(ClauseRetriever retriever, ClauseReranker reranker, InvoiceGuardOptions options)
{
    public const string Keyword = "Keyword (BM25)";
    public const string Vector = "Vector (cosine)";
    public const string Hybrid = "Hybrid (RRF)";
    public const string Reranked = "Hybrid + rerank";

    public static readonly IReadOnlyList<string> Modes = [Keyword, Vector, Hybrid, Reranked];

    private readonly RetrievalSettings _settings = options.Retrieval
        ?? throw new InvalidOperationException("The retrieval eval needs config 'Retrieval'.");

    /// <summary>Scores per query and mode. <paramref name="pause"/> waits between queries for per-minute quotas.</summary>
    public async Task<IReadOnlyList<RetrievalQueryScore>> RunAsync(IReadOnlyList<RetrievalQuery> queries, TimeSpan pause,
        Action<RetrievalQueryScore> report, CancellationToken cancellationToken)
    {
        var scores = new List<RetrievalQueryScore>();
        for (var i = 0; i < queries.Count; i++)
        {
            if (i > 0 && pause > TimeSpan.Zero)
                await Task.Delay(pause, cancellationToken);
            foreach (var score in await ScoreQueryAsync(queries[i], cancellationToken))
            {
                scores.Add(score);
                report(score);
            }
        }
        return scores;
    }

    private async Task<IReadOnlyList<RetrievalQueryScore>> ScoreQueryAsync(RetrievalQuery query,
        CancellationToken cancellationToken)
    {
        var run = InvoiceRun.Start(options);
        var filter = new ClauseFilter(query.VendorId, query.AsOf);
        var scores = new List<RetrievalQueryScore>();
        RetrievalResult? hybrid = null;
        foreach (var (mode, retrievalMode) in new[]
                 {
                     (Keyword, RetrievalMode.Keyword), (Vector, RetrievalMode.Vector), (Hybrid, RetrievalMode.Hybrid),
                 })
        {
            var result = await retriever.SearchAsync(run, [query.Query], filter, retrievalMode, cancellationToken);
            scores.Add(ToScore(query, mode, result));
            if (retrievalMode == RetrievalMode.Hybrid)
                hybrid = result;
        }

        var reranked = hybrid is { Succeeded: true }
            ? await reranker.RerankAsync(run, query.Query, hybrid.Clauses, _settings.ClausesForCheck, cancellationToken)
            : hybrid!;
        scores.Add(ToScore(query, Reranked, reranked));
        return scores;
    }

    private static RetrievalQueryScore ToScore(RetrievalQuery query, string mode, RetrievalResult result) =>
        result.Succeeded
            ? RetrievalScorer.Score(query, mode, [.. result.Clauses.Select(c => c.Clause)])
            : RetrievalScorer.Failed(query, mode, result.Error!);
}
