using InvoiceGuard.Core.Retrieval;

namespace InvoiceGuard.Evals.Scoring;

/// <summary>A labelled section of a knowledge document: the unit retrieval is scored on, whatever the clause size.</summary>
public sealed record CitedSection(string Document, string Section)
{
    public bool Matches(Clause clause) =>
        string.Equals(clause.DocumentId, Document, StringComparison.Ordinal)
        && string.Equals(clause.Section, Section, StringComparison.Ordinal);

    public override string ToString() => $"{Document} § {Section}";
}

/// <summary>One labelled search: the query, its metadata filter and the sections a good search returns.</summary>
public sealed record RetrievalQuery(
    string Id, string Query, string? VendorId, DateOnly? AsOf, IReadOnlyList<CitedSection> Relevant);

/// <summary>The retrieval eval set (<c>evals/retrieval.json</c>).</summary>
/// <param name="KnowledgeFolder">The knowledge base the labels refer to, relative to the evals folder.</param>
public sealed record RetrievalSet(string KnowledgeFolder, IReadOnlyList<RetrievalQuery> Queries);

/// <summary>How one search did. <see cref="Retrieved"/> is the distinct sections in rank order.</summary>
public sealed record RetrievalQueryScore(
    string QueryId,
    string Mode,
    double ReciprocalRank,
    IReadOnlyDictionary<int, double> RecallAtK,
    IReadOnlyList<CitedSection> Retrieved,
    string? Error);

/// <summary>Mean scores for one retrieval mode over the eval set. A failed search scores 0.</summary>
public sealed record RetrievalModeSummary(string Mode, int Queries, double MeanReciprocalRank,
    IReadOnlyDictionary<int, double> MeanRecallAtK, int Failed);

/// <summary>
/// Scores ranked search results against labelled sections. Pure: no I/O, no model.
/// <list type="bullet">
/// <item>recall@k: the share of the relevant sections found in the first k distinct sections.</item>
/// <item>Reciprocal rank: 1 / the rank of the first relevant section, 0 if none came back. Its mean is MRR.</item>
/// </list>
/// Clauses are folded into sections first, so a section split into two clauses counts once, at its best rank.
/// </summary>
public static class RetrievalScorer
{
    public static readonly IReadOnlyList<int> Ks = [1, 3, 5];

    public static RetrievalQueryScore Score(RetrievalQuery query, string mode, IReadOnlyList<Clause> ranked)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(ranked);
        var sections = ranked.Select(c => new CitedSection(c.DocumentId, c.Section)).Distinct().ToList();
        var firstHit = sections.FindIndex(s => query.Relevant.Contains(s));
        var recall = Ks.ToDictionary(k => k, k => query.Relevant.Count == 0
            ? 0
            : (double)sections.Take(k).Count(s => query.Relevant.Contains(s)) / query.Relevant.Count);
        return new(query.Id, mode, firstHit < 0 ? 0 : 1.0 / (firstHit + 1), recall, sections, null);
    }

    public static RetrievalQueryScore Failed(RetrievalQuery query, string mode, string error)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new(query.Id, mode, 0, Ks.ToDictionary(k => k, _ => 0.0), [], error);
    }

    public static RetrievalModeSummary Summarise(string mode, IReadOnlyCollection<RetrievalQueryScore> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        if (scores.Count == 0)
            return new(mode, 0, 0, Ks.ToDictionary(k => k, _ => 0.0), 0);
        return new(mode, scores.Count, scores.Average(s => s.ReciprocalRank),
            Ks.ToDictionary(k => k, k => scores.Average(s => s.RecallAtK[k])), scores.Count(s => s.Error is not null));
    }
}
