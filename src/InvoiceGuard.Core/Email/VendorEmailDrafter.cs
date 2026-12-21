using System.Text;
using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.Email;

/// <summary>
/// Drafts the follow-up email for an escalated invoice. It is only a draft: nothing in the product sends email
/// (SEC-6). Plain template, no model call. The wording comes from the reason code alone (a fixed sentence per code),
/// so invoice text and internal amounts never reach the body. The only invoice-derived text is the invoice number,
/// stripped of control characters and capped in length. Only reasons the vendor can fix go into it; internal ones
/// (approval limits, suspicious text, our own failures) never do.
/// </summary>
public static class VendorEmailDrafter
{
    private static readonly IReadOnlySet<ReasonCode> VendorFixable = new HashSet<ReasonCode>
    {
        ReasonCode.DocumentProblem,
        ReasonCode.MissingPoNumber,
        ReasonCode.UnknownPo,
        ReasonCode.CurrencyMismatch,
        ReasonCode.OverPoTotal,
        ReasonCode.ContractTermsViolation,
    };

    private const int MaxReferenceLength = 40;

    private static string? VendorSentence(ReasonCode code) => code switch
    {
        ReasonCode.DocumentProblem => "The invoice has missing or inconsistent details.",
        ReasonCode.MissingPoNumber => "The invoice does not quote a purchase order number.",
        ReasonCode.UnknownPo => "We could not find the purchase order quoted on the invoice.",
        ReasonCode.CurrencyMismatch => "The invoice currency does not match the purchase order.",
        ReasonCode.OverPoTotal => "The invoice total is higher than the purchase order allows.",
        ReasonCode.ContractTermsViolation =>
            "The invoice does not match the terms of our agreement with you (prices, payment terms or fees).",
        _ => null,
    };

    private static string Sanitise(string value)
    {
        var clean = new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length > MaxReferenceLength ? clean[..MaxReferenceLength] : clean;
    }

    /// <summary>Returns a draft, or null when the decision is an approval or has nothing the vendor can fix.</summary>
    public static VendorEmailDraft? Draft(Decision decision, Invoice? invoice, Vendor? vendor)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.Outcome != DecisionOutcome.Escalated || invoice is null)
            return null;

        var fixable = decision.Reasons.Where(r => VendorFixable.Contains(r.Code)).ToList();
        if (fixable.Count == 0)
            return null;

        var number = invoice.InvoiceNumber is null ? "" : Sanitise(invoice.InvoiceNumber);
        var reference = number.Length == 0 ? "your recent invoice" : $"invoice {number}";
        var body = new StringBuilder();
        body.AppendLine(vendor is null ? "Hello," : $"Hello {vendor.Name},");
        body.AppendLine();
        body.AppendLine($"We could not process {reference} yet, because of the following:");
        body.AppendLine();
        foreach (var code in fixable.Select(r => r.Code).Distinct())
            body.AppendLine($"- {VendorSentence(code)}");
        body.AppendLine();
        body.AppendLine("Could you send a corrected invoice, or reply with the missing details?");
        body.AppendLine();
        body.AppendLine("Kind regards,");
        body.Append("Accounts Payable");

        return new VendorEmailDraft(vendor?.ContactEmail, $"Question about {reference}", body.ToString());
    }
}
