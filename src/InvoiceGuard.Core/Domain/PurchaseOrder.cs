namespace InvoiceGuard.Core.Domain;

/// <summary>A purchase order from the PO database. An invoice may total at most <see cref="ApprovedTotal"/>.</summary>
public sealed record PurchaseOrder(
    string PoNumber,
    string VendorId,
    string Currency,
    IReadOnlyList<PurchaseOrderLine> Lines,
    Money ApprovedTotal);

public sealed record PurchaseOrderLine(string Description, decimal Quantity, Money UnitPrice);
