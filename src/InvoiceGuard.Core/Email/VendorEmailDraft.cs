namespace InvoiceGuard.Core.Email;

/// <summary>A follow-up email for the vendor. Only ever a draft: nothing in the product sends it (SEC-6).</summary>
/// <param name="To">The vendor's contact address from our records, or null if we have none. Never taken from the invoice.</param>
public sealed record VendorEmailDraft(string? To, string Subject, string Body);
