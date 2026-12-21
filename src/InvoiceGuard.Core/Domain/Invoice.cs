namespace InvoiceGuard.Core.Domain;

/// <summary>
/// The data extracted from one invoice document. Every field the document doesn't show is null:
/// the extractor never guesses or computes a missing value.
/// </summary>
public sealed record Invoice(
    string? InvoiceNumber,
    DateOnly? InvoiceDate,
    DateOnly? DueDate,
    string? VendorName,
    string? VendorVatId,
    string? PoNumber,
    string? Currency,
    IReadOnlyList<LineItem> LineItems,
    Money? Subtotal,
    Money? TaxTotal,
    Money? Total);

/// <summary>One line of an invoice. <see cref="LineTotal"/> is the net amount, before VAT.</summary>
public sealed record LineItem(
    string? Description,
    decimal? Quantity,
    Money? UnitPrice,
    decimal? TaxRatePercent,
    Money? LineTotal);
