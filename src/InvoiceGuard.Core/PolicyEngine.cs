using InvoiceGuard.Core.Data;

namespace InvoiceGuard.Core;

/// <summary>
/// Everything the policy engine decides on. The pipeline fills it in; the engine itself does no I/O.
/// </summary>
/// <param name="Verification">Null when extraction failed and the verifier never ran.</param>
/// <param name="SuspiciousText">Instruction-like text any agent found in the document, across every pass.</param>
/// <param name="PurchaseOrder">The PO the invoice quotes, or null if it quotes none or it isn't in the database.</param>
/// <param name="Vendor">The vendor matched by VAT id or name, or null if unknown.</param>
/// <param name="AutoApproveLimit">The auto-approve limit for the invoice currency, or null if none is set.</param>
/// <param name="IsDuplicate">True if this vendor's invoice number was auto-approved before.</param>
public sealed record PolicyInput(
    ExtractionResult Extraction,
    VerificationOutcome? Verification,
    IReadOnlyList<string> SuspiciousText,
    PurchaseOrder? PurchaseOrder,
    Vendor? Vendor,
    Money? AutoApproveLimit,
    bool IsDuplicate);

/// <summary>
/// The only place a <see cref="Decision"/> is made (ARC-5). Plain code, no model: an invoice is auto-approved only
/// when every rule passes, and every failed rule adds a reason. Anything missing or unknown escalates (ERR-4).
/// </summary>
public static class PolicyEngine
{
    public static Decision Decide(PolicyInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reasons = new List<DecisionReason>();
        void Add(ReasonCode code, string message) => reasons.Add(new(code, message));

        foreach (var text in input.SuspiciousText)
            Add(ReasonCode.SuspiciousText, $"The document contains instruction-like text: \"{Shorten(text)}\".");

        var extraction = input.Extraction;
        var invoice = extraction.Invoice;
        if (extraction.Status != ExtractionStatus.Succeeded || invoice is null)
        {
            Add(extraction.Status == ExtractionStatus.CostCapReached ? ReasonCode.CostCapReached : ReasonCode.ExtractionFailed,
                $"Extraction did not succeed: {Sentence(extraction.Error ?? "no invoice data")}");
            return Escalated(reasons);
        }

        AddVerificationReasons(input.Verification, Add);
        AddVendorAndPoReasons(input, invoice, Add);
        AddAmountReasons(input, invoice, Add);

        if (input.IsDuplicate)
            Add(ReasonCode.DuplicateInvoice, $"Invoice {invoice.InvoiceNumber} from this vendor was already approved.");

        return reasons.Count == 0 ? new Decision(DecisionOutcome.AutoApproved, []) : Escalated(reasons);
    }

    /// <summary>Escalates for a failure outside the rules (a crash, an audit write that failed).</summary>
    public static Decision Escalate(ReasonCode code, string message) =>
        new(DecisionOutcome.Escalated, [new DecisionReason(code, message)]);

    /// <summary>Adds a reason to an existing decision. An approval becomes an escalation.</summary>
    public static Decision Escalate(Decision decision, ReasonCode code, string message)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return new(DecisionOutcome.Escalated, [.. decision.Reasons, new DecisionReason(code, message)]);
    }

    private static void AddVerificationReasons(VerificationOutcome? verification, Action<ReasonCode, string> add)
    {
        if (verification is null)
        {
            add(ReasonCode.VerificationIncomplete, "The invoice was not verified.");
            return;
        }

        if (verification.Status != VerificationStatus.Completed)
        {
            add(verification.Status == VerificationStatus.CostCapReached
                    ? ReasonCode.CostCapReached
                    : ReasonCode.VerificationIncomplete,
                $"Verification did not complete: {Sentence(verification.Error ?? "unknown error")}");
        }

        foreach (var issue in verification.Result.Issues.Where(i => i.Severity == IssueSeverity.Error))
        {
            // The model pass's own failure is already covered by the status above.
            if (issue.Source == IssueSource.Model && verification.Status != VerificationStatus.Completed
                && issue.Field == "verification")
                continue;
            add(issue.Source == IssueSource.Rules ? ReasonCode.DocumentProblem : ReasonCode.ExtractionMismatch,
                $"{issue.Field}: {issue.Message}");
        }
    }

    private static void AddVendorAndPoReasons(PolicyInput input, Invoice invoice, Action<ReasonCode, string> add)
    {
        var vendor = input.Vendor;
        if (vendor is null)
            add(ReasonCode.UnknownVendor, $"Vendor '{invoice.VendorName ?? "(none)"}' is not in the vendor list.");
        else
        {
            if (!vendor.IsApproved)
                add(ReasonCode.VendorNotApproved, $"Vendor {vendor.VendorId} is not an approved vendor.");
            var invoiceVat = VatIds.Key(invoice.VendorVatId);
            var knownVat = VatIds.Key(vendor.VatId);
            if (knownVat is not null && invoiceVat is null)
                add(ReasonCode.VendorMismatch,
                    $"The invoice shows no VAT id, but vendor {vendor.VendorId} has one on file.");
            else if (invoiceVat is not null && knownVat is not null && !string.Equals(invoiceVat, knownVat, StringComparison.Ordinal))
                add(ReasonCode.VendorMismatch,
                    $"The invoice VAT id {invoice.VendorVatId} differs from vendor {vendor.VendorId}'s VAT id on file.");
        }

        if (string.IsNullOrWhiteSpace(invoice.PoNumber))
            add(ReasonCode.MissingPoNumber, "The invoice quotes no PO number.");
        else if (input.PurchaseOrder is null)
            add(ReasonCode.UnknownPo, $"PO {invoice.PoNumber} was not found.");
        else if (vendor is not null && !string.Equals(input.PurchaseOrder.VendorId, vendor.VendorId, StringComparison.Ordinal))
            add(ReasonCode.VendorMismatch, $"PO {input.PurchaseOrder.PoNumber} belongs to another vendor.");
    }

    private static void AddAmountReasons(PolicyInput input, Invoice invoice, Action<ReasonCode, string> add)
    {
        // A missing total is already a DocumentProblem from the verifier's required-field check.
        if (invoice.Total is not { } total)
            return;

        if (input.PurchaseOrder is { } po)
        {
            if (!string.Equals(total.Currency, po.Currency, StringComparison.Ordinal))
                add(ReasonCode.CurrencyMismatch, $"The invoice is in {total.Currency}; PO {po.PoNumber} is in {po.Currency}.");
            else if (total.Amount > po.ApprovedTotal.Amount)
                add(ReasonCode.OverPoTotal, $"The total {total} is more than PO {po.PoNumber}'s approved {po.ApprovedTotal}.");
        }

        if (input.AutoApproveLimit is not { } limit)
            add(ReasonCode.NoApprovalLimit, $"No auto-approve limit is set for {total.Currency}.");
        else if (!string.Equals(limit.Currency, total.Currency, StringComparison.Ordinal))
            add(ReasonCode.NoApprovalLimit, $"The auto-approve limit is in {limit.Currency}, not {total.Currency}.");
        else if (total.Amount > limit.Amount)
            add(ReasonCode.OverApprovalLimit, $"The total {total} is above the auto-approve limit of {limit}.");
    }

    private static Decision Escalated(List<DecisionReason> reasons) => new(DecisionOutcome.Escalated, reasons);

    private static string Sentence(string text) => text.TrimEnd().EndsWith('.') ? text.TrimEnd() : text.TrimEnd() + ".";

    private static string Shorten(string text) => text.Length <= 200 ? text : string.Concat(text.AsSpan(0, 200), "...");
}
