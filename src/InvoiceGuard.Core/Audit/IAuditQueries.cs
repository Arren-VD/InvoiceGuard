using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.Audit;

/// <summary>
/// What one invoice run cost, summed over its model calls. <see cref="FileName"/> and <see cref="Outcome"/> come from
/// the run's decision and are null when the run has none (it was cancelled before it decided).
/// </summary>
public sealed record RunCostSummary(
    string RunId,
    DateTimeOffset StartedAt,
    string? FileName,
    DecisionOutcome? Outcome,
    IReadOnlyList<string> Models,
    int Calls,
    long InputTokens,
    long OutputTokens,
    long LatencyMs,
    decimal CostUsd);

/// <summary>
/// The read side of the audit trail, for the review queue, the decision history and the cost report. Read-only:
/// nothing here changes a decision. Implemented in <c>InvoiceGuard.Infrastructure</c> on SQLite.
/// </summary>
public interface IAuditQueries
{
    /// <summary>The latest decisions, newest first; only those with <paramref name="outcome"/> when it is given.</summary>
    Task<IReadOnlyList<DecisionAudit>> ListDecisionsAsync(
        DecisionOutcome? outcome, int limit, CancellationToken cancellationToken = default);

    /// <summary>The latest runs that made at least one model call, newest first, with their summed cost.</summary>
    Task<IReadOnlyList<RunCostSummary>> ListRunCostsAsync(int limit, CancellationToken cancellationToken = default);
}
