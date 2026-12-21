using InvoiceGuard.Core.Audit;

namespace InvoiceGuard.Core.Tests.Fixtures;

/// <summary>Audit log whose writes always fail with the given exception. Counts attempts. Reads find nothing.</summary>
public sealed class ThrowingAuditLog(Exception exception) : IAuditLog
{
    public int Attempts { get; private set; }

    public Task RecordModelCallAsync(ModelCallAudit entry, CancellationToken cancellationToken = default)
    {
        Attempts++;
        throw exception;
    }

    public Task RecordDecisionAsync(DecisionAudit entry, CancellationToken cancellationToken = default)
    {
        Attempts++;
        throw exception;
    }

    public Task<bool> HasAutoApprovedAsync(string vendorId, string invoiceNumber, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    public Task<ModelUsage> GetModelUsageSinceAsync(DateTimeOffset since, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ModelUsage(0, 0m));
}
