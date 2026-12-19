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

/// <summary>A purchase order from the PO database. An invoice may total at most <see cref="ApprovedTotal"/>.</summary>
public sealed record PurchaseOrder(
    string PoNumber,
    string VendorId,
    string Currency,
    IReadOnlyList<PurchaseOrderLine> Lines,
    Money ApprovedTotal);

public sealed record PurchaseOrderLine(string Description, decimal Quantity, Money UnitPrice);

/// <summary>A vendor from the PO database. <see cref="ContactEmail"/> comes from our records, never from an invoice.</summary>
public sealed record Vendor(string VendorId, string Name, string? VatId, string? ContactEmail, bool IsApproved);

public enum IssueSeverity { Info, Warning, Error }

/// <summary>Who raised an issue: the plain-code checks (a problem in the document) or the model pass.</summary>
public enum IssueSource { Rules, Model }

public sealed record VerificationIssue(
    string Field, string Message, IssueSeverity Severity, IssueSource Source = IssueSource.Rules);

/// <summary>What the verifier found. A model can flag issues here; it never approves anything.</summary>
public sealed record VerificationResult(IReadOnlyList<VerificationIssue> Issues)
{
    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);
}

public enum DecisionOutcome { AutoApproved, Escalated }

/// <summary>Why an invoice was escalated. The code decides whether the vendor is asked to fix something.</summary>
public enum ReasonCode
{
    ExtractionFailed,
    CostCapReached,
    VerificationIncomplete,
    /// <summary>A plain-code check found a problem in the document itself (missing field, sums that don't add up).</summary>
    DocumentProblem,
    /// <summary>The model pass says the extracted data differs from the document.</summary>
    ExtractionMismatch,
    SuspiciousText,
    MissingPoNumber,
    UnknownPo,
    UnknownVendor,
    VendorNotApproved,
    VendorMismatch,
    CurrencyMismatch,
    OverPoTotal,
    NoApprovalLimit,
    OverApprovalLimit,
    DuplicateInvoice,
    ProcessingError,
    /// <summary>The invoice ran past its time limit (config <c>MaxSecondsPerInvoice</c>), usually a slow model API.</summary>
    TimedOut,
    DecisionNotRecorded,
}

public sealed record DecisionReason(ReasonCode Code, string Message);

/// <summary>
/// The final approve/escalate decision. Only <c>PolicyEngine</c> (plain code) produces one. An approval has no
/// reasons; an escalation has at least one.
/// </summary>
public sealed record Decision(DecisionOutcome Outcome, IReadOnlyList<DecisionReason> Reasons);
