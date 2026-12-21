namespace InvoiceGuard.Core.Domain;

/// <summary>A vendor from the PO database. <see cref="ContactEmail"/> comes from our records, never from an invoice.</summary>
public sealed record Vendor(string VendorId, string Name, string? VatId, string? ContactEmail, bool IsApproved);
