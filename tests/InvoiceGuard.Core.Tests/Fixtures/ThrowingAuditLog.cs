using InvoiceGuard.Core.Audit;

namespace InvoiceGuard.Core.Tests.Fixtures;

/// <summary>Audit log whose write always fails with the given exception. Counts attempts.</summary>
public sealed class ThrowingAuditLog(Exception exception) : IAuditLog
{
    public int Attempts { get; private set; }

    public Task RecordModelCallAsync(ModelCallAudit entry, CancellationToken cancellationToken = default)
    {
        Attempts++;
        throw exception;
    }
}
