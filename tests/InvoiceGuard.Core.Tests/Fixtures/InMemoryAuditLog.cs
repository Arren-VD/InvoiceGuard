using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.Tests.Fixtures;

public sealed class InMemoryAuditLog : IAuditLog
{
    public List<ModelCallAudit> Entries { get; } = [];
    public List<DecisionAudit> Decisions { get; } = [];

    public Task RecordModelCallAsync(ModelCallAudit entry, CancellationToken cancellationToken = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }

    public Task RecordDecisionAsync(DecisionAudit entry, CancellationToken cancellationToken = default)
    {
        Decisions.Add(entry);
        return Task.CompletedTask;
    }

    public Task<bool> HasAutoApprovedAsync(string vendorId, string invoiceNumber, CancellationToken cancellationToken = default) =>
        Task.FromResult(Decisions.Any(d =>
            d.Outcome == DecisionOutcome.AutoApproved
            && string.Equals(d.VendorId, vendorId, StringComparison.Ordinal)
            && string.Equals(d.InvoiceNumber?.Trim(), invoiceNumber.Trim(), StringComparison.OrdinalIgnoreCase)));

    public Task<ModelUsage> GetModelUsageSinceAsync(DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        var today = Entries.Where(e => e.Timestamp >= since).ToList();
        return Task.FromResult(new ModelUsage(today.Count, today.Sum(e => e.EstimatedCostUsd)));
    }
}
