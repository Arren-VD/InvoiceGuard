namespace InvoiceGuard.Core.Retrieval;

/// <summary>
/// One retrievable piece of a <see cref="KnowledgeDocument"/>: a section, or part of a long one. It carries its
/// document's metadata, so search can filter on vendor and date without a join in the caller.
/// </summary>
/// <param name="ClauseId">Stable id, <c>{document id}#{section slug}</c>, plus <c>-2</c>, <c>-3</c> for later parts.</param>
/// <param name="Section">The section heading the clause comes from, such as "4. Payment terms".</param>
public sealed record Clause(
    string ClauseId,
    string DocumentId,
    string DocumentTitle,
    KnowledgeKind Kind,
    string? VendorId,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo,
    string Section,
    string Text)
{
    /// <summary>
    /// The text that is embedded and keyword-indexed: the clause with its document title and section heading, so a
    /// clause such as "within 30 days" is still found by a query about payment terms.
    /// </summary>
    public string SearchText => $"{DocumentTitle}. {Section}.\n{Text}";
}

/// <summary>A clause with its score from one search. Higher is better; scores from different searches don't compare.</summary>
public sealed record ScoredClause(Clause Clause, double Score);

/// <summary>
/// Metadata filter for a search. A clause matches when it belongs to <see cref="VendorId"/>'s contract or to a policy
/// (no vendor), and its document applies on <see cref="AsOf"/>. Another vendor's contract never matches.
/// </summary>
/// <param name="VendorId">The invoice's vendor; null to search policies only.</param>
/// <param name="AsOf">The invoice date; null to ignore the documents' effective dates.</param>
public sealed record ClauseFilter(string? VendorId, DateOnly? AsOf)
{
    public bool Matches(Clause clause)
    {
        ArgumentNullException.ThrowIfNull(clause);
        if (clause.VendorId is not null && !string.Equals(clause.VendorId, VendorId, StringComparison.Ordinal))
            return false;
        if (AsOf is not { } day)
            return true;
        return (clause.EffectiveFrom is null || clause.EffectiveFrom <= day)
            && (clause.EffectiveTo is null || day <= clause.EffectiveTo);
    }
}
