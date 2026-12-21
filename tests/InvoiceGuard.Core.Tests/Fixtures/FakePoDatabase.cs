using InvoiceGuard.Core.Data;
using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.Tests.Fixtures;

/// <summary>In-memory IPoDatabase. Set <see cref="Failure"/> to make every lookup throw.</summary>
public sealed class FakePoDatabase : IPoDatabase
{
    public Vendor? Vendor { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    public Money? Limit { get; set; }
    public Exception? Failure { get; set; }

    public Task<PurchaseOrder?> FindPurchaseOrderAsync(string poNumber, CancellationToken cancellationToken = default) =>
        Failure is null ? Task.FromResult(PurchaseOrder) : throw Failure;

    public Task<Vendor?> FindVendorAsync(string? vatId, string? name, CancellationToken cancellationToken = default) =>
        Failure is null ? Task.FromResult(Vendor) : throw Failure;

    public Task<Money?> GetAutoApproveLimitAsync(string currency, CancellationToken cancellationToken = default) =>
        Failure is null ? Task.FromResult(Limit) : throw Failure;
}
