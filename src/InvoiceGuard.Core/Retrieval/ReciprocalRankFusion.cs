namespace InvoiceGuard.Core.Retrieval;

/// <summary>
/// Merges ranked lists (keyword and vector results, for one query or several) with reciprocal rank fusion: a clause
/// scores the sum of 1 / (k + rank) over every list it is in. Only ranks count, so BM25 and cosine scores, which have
/// different scales, need no tuning against each other. Ties go to the clause id, so the order is deterministic.
/// </summary>
public static class ReciprocalRankFusion
{
    /// <summary>The usual constant from the original paper (Cormack et al., 2009); it damps the weight of the top ranks.</summary>
    public const int DefaultK = 60;

    public static IReadOnlyList<ScoredClause> Fuse(IEnumerable<IReadOnlyList<ScoredClause>> rankedLists, int k = DefaultK)
    {
        ArgumentNullException.ThrowIfNull(rankedLists);
        ArgumentOutOfRangeException.ThrowIfNegative(k);

        var scores = new Dictionary<string, (Clause Clause, double Score)>(StringComparer.Ordinal);
        foreach (var list in rankedLists)
        {
            // A clause counts once per list, at its best rank.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var rank = 0; rank < list.Count; rank++)
            {
                var clause = list[rank].Clause;
                if (!seen.Add(clause.ClauseId))
                    continue;
                var add = 1.0 / (k + rank + 1);
                scores[clause.ClauseId] = scores.TryGetValue(clause.ClauseId, out var entry)
                    ? (entry.Clause, entry.Score + add)
                    : (clause, add);
            }
        }

        return [.. scores.Values
            .OrderByDescending(e => e.Score)
            .ThenBy(e => e.Clause.ClauseId, StringComparer.Ordinal)
            .Select(e => new ScoredClause(e.Clause, e.Score))];
    }
}
