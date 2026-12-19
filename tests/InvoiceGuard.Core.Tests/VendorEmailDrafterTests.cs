namespace InvoiceGuard.Core.Tests;

public class VendorEmailDrafterTests
{
    private static readonly Vendor Acme = new("V1", "Acme BV", "BE0123456789", "ap@acme.example", true);

    private static Invoice Inv(string? number = "INV-1") =>
        new(number, null, null, "Acme BV", null, null, "EUR", [], null, null, null);

    private static Decision Escalated(params DecisionReason[] reasons) => new(DecisionOutcome.Escalated, reasons);

    [Fact]
    public void Draft_Approval_ReturnsNull() =>
        Assert.Null(VendorEmailDrafter.Draft(new Decision(DecisionOutcome.AutoApproved, []), Inv(), Acme));

    [Fact]
    public void Draft_NullInvoice_ReturnsNull() =>
        Assert.Null(VendorEmailDrafter.Draft(Escalated(new DecisionReason(ReasonCode.UnknownPo, "x")), null, Acme));

    [Fact]
    public void Draft_NullDecision_Throws() =>
        Assert.Throws<ArgumentNullException>(() => VendorEmailDrafter.Draft(null!, Inv(), Acme));

    [Theory]
    [InlineData(ReasonCode.SuspiciousText)]
    [InlineData(ReasonCode.OverApprovalLimit)]
    [InlineData(ReasonCode.NoApprovalLimit)]
    [InlineData(ReasonCode.VendorNotApproved)]
    [InlineData(ReasonCode.UnknownVendor)]
    [InlineData(ReasonCode.VendorMismatch)]
    [InlineData(ReasonCode.DuplicateInvoice)]
    [InlineData(ReasonCode.ProcessingError)]
    [InlineData(ReasonCode.DecisionNotRecorded)]
    [InlineData(ReasonCode.ExtractionFailed)]
    [InlineData(ReasonCode.CostCapReached)]
    [InlineData(ReasonCode.VerificationIncomplete)]
    [InlineData(ReasonCode.ExtractionMismatch)]
    public void Draft_OnlyInternalReason_ReturnsNull(ReasonCode code) =>
        Assert.Null(VendorEmailDrafter.Draft(Escalated(new DecisionReason(code, "internal")), Inv(), Acme));

    [Theory]
    [InlineData(ReasonCode.DocumentProblem)]
    [InlineData(ReasonCode.MissingPoNumber)]
    [InlineData(ReasonCode.UnknownPo)]
    [InlineData(ReasonCode.CurrencyMismatch)]
    [InlineData(ReasonCode.OverPoTotal)]
    public void Draft_VendorFixableReason_ReturnsDraftWithMessage(ReasonCode code)
    {
        var draft = VendorEmailDrafter.Draft(Escalated(new DecisionReason(code, "please fix FOO")), Inv(), Acme);
        Assert.NotNull(draft);
        Assert.Contains("please fix FOO", draft.Body);
    }

    [Fact]
    public void Draft_MixedReasons_BodyHasOnlyVendorFixableMessages()
    {
        var d = Escalated(
            new DecisionReason(ReasonCode.MissingPoNumber, "no PO quoted"),
            new DecisionReason(ReasonCode.OverApprovalLimit, "SECRET-LIMIT"),
            new DecisionReason(ReasonCode.SuspiciousText, "SECRET-INJECTION"),
            new DecisionReason(ReasonCode.DuplicateInvoice, "SECRET-DUP"));
        var body = VendorEmailDrafter.Draft(d, Inv(), Acme)!.Body;
        Assert.Contains("no PO quoted", body);
        Assert.DoesNotContain("SECRET", body);
    }

    [Fact]
    public void Draft_RecipientComesFromVendorRecords()
    {
        var draft = VendorEmailDrafter.Draft(Escalated(new DecisionReason(ReasonCode.UnknownPo, "x")), Inv(), Acme)!;
        Assert.Equal("ap@acme.example", draft.To);
    }

    [Fact]
    public void Draft_VendorNull_HasNoRecipientAndGenericGreeting()
    {
        var draft = VendorEmailDrafter.Draft(Escalated(new DecisionReason(ReasonCode.UnknownPo, "x")), Inv(), null)!;
        Assert.Null(draft.To);
        Assert.StartsWith("Hello,", draft.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Draft_VendorWithoutEmail_HasNullRecipient()
    {
        var draft = VendorEmailDrafter.Draft(Escalated(new DecisionReason(ReasonCode.UnknownPo, "x")), Inv(), Acme with { ContactEmail = null })!;
        Assert.Null(draft.To);
    }

    [Fact]
    public void Draft_Greeting_UsesVendorNameFromRecordsNotInvoice()
    {
        var invoice = Inv() with { VendorName = "Evil Corp" };
        var draft = VendorEmailDrafter.Draft(Escalated(new DecisionReason(ReasonCode.UnknownPo, "x")), invoice, Acme)!;
        Assert.StartsWith("Hello Acme BV,", draft.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Evil Corp", draft.Body);
    }

    [Fact]
    public void Draft_WithInvoiceNumber_SubjectNamesIt()
    {
        var draft = VendorEmailDrafter.Draft(Escalated(new DecisionReason(ReasonCode.UnknownPo, "x")), Inv("INV-77"), Acme)!;
        Assert.Contains("INV-77", draft.Subject);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Draft_MissingInvoiceNumber_SubjectSaysYourRecentInvoice(string? number)
    {
        var draft = VendorEmailDrafter.Draft(Escalated(new DecisionReason(ReasonCode.UnknownPo, "x")), Inv(number), Acme)!;
        Assert.Contains("your recent invoice", draft.Subject);
    }
}
