using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.Data;

/// <summary>Reference data the policy engine checks an invoice against: POs, vendors and approval limits.</summary>
public interface IPoDatabase
{
    Task<PurchaseOrder?> FindPurchaseOrderAsync(string poNumber, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds a vendor by VAT id when one is given and known, otherwise by exact name (case-insensitive). The caller
    /// still compares the VAT ids: a name match with a different VAT id is not the same vendor.
    /// </summary>
    Task<Vendor?> FindVendorAsync(string? vatId, string? name, CancellationToken cancellationToken = default);

    /// <summary>The largest invoice total that may be auto-approved in this currency, or null if none is set.</summary>
    Task<Money?> GetAutoApproveLimitAsync(string currency, CancellationToken cancellationToken = default);
}
