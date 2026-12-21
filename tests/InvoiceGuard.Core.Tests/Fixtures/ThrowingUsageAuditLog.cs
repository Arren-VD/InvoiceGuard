using InvoiceGuard.Core.Audit;

namespace InvoiceGuard.Core.Tests.Fixtures;

/// <summary>Audit log whose usage read fails with the given exception; writes go to an in-memory list.</summary>
public sealed class ThrowingUsageAuditLog(Exception exception) : IAuditLog
{
    public List<ModelCallAudit> Entries { get; } = [];

    public Task RecordModelCallAsync(ModelCallAudit entry, CancellationToken cancellationToken = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }

    public Task RecordDecisionAsync(DecisionAudit entry, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<bool> HasAutoApprovedAsync(string vendorId, string invoiceNumber, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    public Task<ModelUsage> GetModelUsageSinceAsync(DateTimeOffset since, CancellationToken cancellationToken = default) =>
        throw exception;
}
