using System.Text;

namespace InvoiceGuard.Core;

/// <param name="To">The vendor's contact address from our records, or null if we have none. Never taken from the invoice.</param>
public sealed record VendorEmailDraft(string? To, string Subject, string Body);

/// <summary>
/// Drafts the follow-up email for an escalated invoice. It is only a draft: nothing in the product sends email
/// (SEC-6). Plain template, no model call, so invoice text can't steer what the email says. Only reasons the vendor
/// can fix go into it; internal ones (approval limits, suspicious text, our own failures) never do.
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
    };

    /// <summary>Returns a draft, or null when the decision is an approval or has nothing the vendor can fix.</summary>
    public static VendorEmailDraft? Draft(Decision decision, Invoice? invoice, Vendor? vendor)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.Outcome != DecisionOutcome.Escalated || invoice is null)
            return null;

        var fixable = decision.Reasons.Where(r => VendorFixable.Contains(r.Code)).ToList();
        if (fixable.Count == 0)
            return null;

        var reference = string.IsNullOrWhiteSpace(invoice.InvoiceNumber) ? "your recent invoice" : $"invoice {invoice.InvoiceNumber}";
        var body = new StringBuilder();
        body.AppendLine(vendor is null ? "Hello," : $"Hello {vendor.Name},");
        body.AppendLine();
        body.AppendLine($"We could not process {reference} yet, because of the following:");
        body.AppendLine();
        foreach (var reason in fixable)
            body.AppendLine($"- {reason.Message}");
        body.AppendLine();
        body.AppendLine("Could you send a corrected invoice, or reply with the missing details?");
        body.AppendLine();
        body.AppendLine("Kind regards,");
        body.Append("Accounts Payable");

        return new VendorEmailDraft(vendor?.ContactEmail, $"Question about {reference}", body.ToString());
    }
}
