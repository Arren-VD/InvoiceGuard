namespace InvoiceGuard.Core;

/// <summary>An amount of money. The currency code (ISO 4217, e.g. "EUR") always travels with the amount.</summary>
public sealed record Money(decimal Amount, string Currency)
{
    public override string ToString() => $"{Amount} {Currency}";
}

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

public sealed record LineItem(
    string? Description,
    decimal? Quantity,
    Money? UnitPrice,
    decimal? TaxRatePercent,
    Money? LineTotal);

/// <summary>A purchase order from the PO database.</summary>
public sealed record PurchaseOrder(
    string PoNumber,
    string VendorName,
    string Currency,
    IReadOnlyList<PurchaseOrderLine> Lines,
    Money ApprovedTotal);

public sealed record PurchaseOrderLine(string Description, decimal Quantity, Money UnitPrice);

public enum IssueSeverity { Info, Warning, Error }

public sealed record VerificationIssue(string Field, string Message, IssueSeverity Severity);

/// <summary>What the verifier found. A model can flag issues here; it never approves anything.</summary>
public sealed record VerificationResult(IReadOnlyList<VerificationIssue> Issues)
{
    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);
}

public enum DecisionOutcome { AutoApproved, Escalated }

/// <summary>The final approve/escalate decision. Only <c>PolicyEngine</c> (plain code) produces one.</summary>
public sealed record Decision(DecisionOutcome Outcome, IReadOnlyList<string> Reasons);
