using InvoiceGuard.Core.Domain;
using InvoiceGuard.Core.Email;

namespace InvoiceGuard.Core.Tests.Email;

public class VendorEmailDrafterContractTests
{
    private static readonly Vendor Acme = new("V1", "Acme BV", "BE0123456789", "ap@acme.example", true);

    private static Invoice Inv() => new("INV-1", null, null, "Acme BV", null, null, "EUR", [], null, null, null);

    [Fact]
    public void Draft_ContractTermsViolation_UsesFixedSentenceAndNoClauseText()
    {
        var reason = new DecisionReason(ReasonCode.ContractTermsViolation,
            "due_date (2026-04-15) breaks contract-v1#payment, \"SECRET QUOTE\": nope.");

        var draft = VendorEmailDrafter.Draft(new Decision(DecisionOutcome.Escalated, [reason]), Inv(), Acme);

        Assert.NotNull(draft);
        Assert.Contains("terms of our agreement", draft.Body);
        Assert.DoesNotContain("SECRET QUOTE", draft.Body);
        Assert.DoesNotContain("contract-v1", draft.Body);
    }

    [Fact]
    public void Draft_ContractCheckIncompleteOnly_ReturnsNull()
    {
        var reason = new DecisionReason(ReasonCode.ContractCheckIncomplete, "failed");

        Assert.Null(VendorEmailDrafter.Draft(new Decision(DecisionOutcome.Escalated, [reason]), Inv(), Acme));
    }
}
