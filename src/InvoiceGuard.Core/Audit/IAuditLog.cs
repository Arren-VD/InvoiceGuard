using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.Audit;

/// <summary>One row per model call, written whether the call succeeded or not.</summary>
public sealed record ModelCallAudit(
    DateTimeOffset Timestamp,
    string RunId,
    string Agent,
    string RequestedModel,
    string? ServedModel,
    long InputTokens,
    long OutputTokens,
    long CacheCreationInputTokens,
    long CacheReadInputTokens,
    long LatencyMs,
    decimal EstimatedCostUsd,
    string Outcome);

/// <summary>
/// One row per decision. <see cref="VendorId"/> is from the PO database, so it is null for an unknown vendor;
/// <see cref="VendorName"/>, <see cref="InvoiceNumber"/> and <see cref="Total"/> are as extracted, so a reviewer can
/// tell invoices apart. All three are null when nothing was extracted.
/// </summary>
public sealed record DecisionAudit(
    DateTimeOffset Timestamp,
    string RunId,
    string FileName,
    string? VendorId,
    string? VendorName,
    string? InvoiceNumber,
    Money? Total,
    DecisionOutcome Outcome,
    IReadOnlyList<DecisionReason> Reasons,
    decimal CostUsd);

/// <summary>
/// The append-only audit trail (DAT-4): every model call and every decision. Implemented in
/// <c>InvoiceGuard.Infrastructure</c> on SQLite.
/// </summary>
public interface IAuditLog
{
    Task RecordModelCallAsync(ModelCallAudit entry, CancellationToken cancellationToken = default);

    Task RecordDecisionAsync(DecisionAudit entry, CancellationToken cancellationToken = default);

    /// <summary>True if this vendor's invoice with this number was auto-approved before (duplicate check).</summary>
    Task<bool> HasAutoApprovedAsync(string vendorId, string invoiceNumber, CancellationToken cancellationToken = default);

    /// <summary>
    /// How many model calls were recorded at or after <paramref name="since"/>, and what they cost. The daily limits
    /// (config <c>MaxDailyModelCalls</c>, <c>MaxDailyCostUsd</c>) are checked against it before every call.
    /// </summary>
    Task<ModelUsage> GetModelUsageSinceAsync(DateTimeOffset since, CancellationToken cancellationToken = default);
}

/// <summary>A count of model calls and their summed estimated cost.</summary>
public sealed record ModelUsage(int Calls, decimal CostUsd);
