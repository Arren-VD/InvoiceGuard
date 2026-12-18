using InvoiceGuard.Core.Audit;

namespace InvoiceGuard.Core.Tests.Fixtures;

public sealed class InMemoryAuditLog : IAuditLog
{
    public List<ModelCallAudit> Entries { get; } = [];

    public Task RecordModelCallAsync(ModelCallAudit entry, CancellationToken cancellationToken = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}
