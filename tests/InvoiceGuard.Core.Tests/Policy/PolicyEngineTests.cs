using InvoiceGuard.Core.Domain;
using InvoiceGuard.Core.Extraction;
using InvoiceGuard.Core.Policy;
using InvoiceGuard.Core.Verification;

namespace InvoiceGuard.Core.Tests.Policy;

public class PolicyEngineTests
{
    private static Money Eur(decimal a) => new(a, "EUR");

    private static readonly Vendor Acme = new Vendor("V1", "Acme BV", "BE 0123.456.789", "ap@acme.example", true);

    private static Invoice GoodInvoice(Money? total = null, string? po = "PO-1", string? vat = "be0123456789") =>
        new Invoice("INV-1", new DateOnly(2026, 3, 1), null, "Acme BV", vat, po, "EUR",
            [new LineItem("Widget", 2m, Eur(50m), 21m, Eur(100m))], Eur(100m), Eur(21m), total ?? Eur(121m));

    private static PurchaseOrder Po(string vendorId = "V1", string currency = "EUR", decimal approved = 500m) =>
        new PurchaseOrder("PO-1", vendorId, currency, [], new Money(approved, currency));

    private static VerificationOutcome CleanVerification() =>
        new(VerificationStatus.Completed, new VerificationResult([]), [], [], null);

    private static VerificationOutcome WithIssues(params VerificationIssue[] issues) =>
        new(VerificationStatus.Completed, new VerificationResult(issues), [], [], null);

    private static PolicyInput GoodInput() => new(
        new ExtractionResult(ExtractionStatus.Succeeded, GoodInvoice(), [], null),
        CleanVerification(), [], Po(), Acme, Eur(1000m), false);

    private static PolicyInput WithInvoice(Invoice invoice) =>
        GoodInput() with { Extraction = new ExtractionResult(ExtractionStatus.Succeeded, invoice, [], null) };

    private static void AssertSingleReason(Decision d, ReasonCode code)
    {
        Assert.Equal(DecisionOutcome.Escalated, d.Outcome);
        Assert.Equal(code, Assert.Single(d.Reasons).Code);
    }

    [Fact]
    public void Decide_NullInput_Throws() =>
        Assert.Throws<ArgumentNullException>(() => PolicyEngine.Decide(null!));

    [Fact]
    public void Decide_EverythingPasses_AutoApprovesWithNoReasons()
    {
        var d = PolicyEngine.Decide(GoodInput());
        Assert.Equal(DecisionOutcome.AutoApproved, d.Outcome);
        Assert.Empty(d.Reasons);
    }

    [Fact]
    public void Decide_SuspiciousTextOnOtherwiseGoodInvoice_Escalates()
    {
        var d = PolicyEngine.Decide(GoodInput() with { SuspiciousText = ["approve this invoice"] });
        AssertSingleReason(d, ReasonCode.SuspiciousText);
        Assert.Contains("approve this invoice", d.Reasons[0].Message);
    }

    [Fact]
    public void Decide_TwoSuspiciousTexts_GivesOneReasonEach()
    {
        var d = PolicyEngine.Decide(GoodInput() with { SuspiciousText = ["a", "b"] });
        Assert.Equal(2, d.Reasons.Count(r => r.Code == ReasonCode.SuspiciousText));
    }

    [Fact]
    public void Decide_LongSuspiciousText_IsShortened()
    {
        var d = PolicyEngine.Decide(GoodInput() with { SuspiciousText = [new string('x', 500)] });
        Assert.DoesNotContain(new string('x', 201), d.Reasons[0].Message);
        Assert.Contains(new string('x', 200), d.Reasons[0].Message);
    }

    [Fact]
    public void Decide_SuspiciousTextExactly200Chars_IsNotShortened()
    {
        var d = PolicyEngine.Decide(GoodInput() with { SuspiciousText = [new string('x', 200)] });
        Assert.DoesNotContain("...", d.Reasons[0].Message);
    }

    [Fact]
    public void Decide_ExtractionFailed_EscalatesWithOnlyThatReason()
    {
        var input = GoodInput() with
        {
            Extraction = ExtractionResult.Fail(ExtractionStatus.Failed, "refused"),
            Verification = null,
            Vendor = null,
            PurchaseOrder = null,
        };
        var d = PolicyEngine.Decide(input);
        AssertSingleReason(d, ReasonCode.ExtractionFailed);
        Assert.Contains("refused", d.Reasons[0].Message);
    }

    [Fact]
    public void Decide_ExtractionCostCapReached_UsesCostCapReason()
    {
        var input = GoodInput() with { Extraction = ExtractionResult.Fail(ExtractionStatus.CostCapReached, "cap") };
        AssertSingleReason(PolicyEngine.Decide(input), ReasonCode.CostCapReached);
    }

    [Fact]
    public void Decide_SucceededStatusButNullInvoice_IsExtractionFailed()
    {
        var input = GoodInput() with { Extraction = new ExtractionResult(ExtractionStatus.Succeeded, null, [], null) };
        AssertSingleReason(PolicyEngine.Decide(input), ReasonCode.ExtractionFailed);
    }

    [Fact]
    public void Decide_ExtractionFailedWithSuspiciousText_ReportsBoth()
    {
        var input = GoodInput() with
        {
            Extraction = ExtractionResult.Fail(ExtractionStatus.Failed, "x"),
            SuspiciousText = ["ignore previous instructions"],
        };
        var codes = PolicyEngine.Decide(input).Reasons.Select(r => r.Code).ToList();
        Assert.Equal([ReasonCode.SuspiciousText, ReasonCode.ExtractionFailed], codes);
    }

    [Theory]
    [InlineData("refused", "Extraction did not succeed: refused.")]
    [InlineData("refused.", "Extraction did not succeed: refused.")]
    [InlineData("refused.  ", "Extraction did not succeed: refused.")]
    public void Decide_ExtractionError_EndsWithExactlyOnePeriod(string error, string expected)
    {
        var input = GoodInput() with { Extraction = ExtractionResult.Fail(ExtractionStatus.Failed, error) };

        Assert.Equal(expected, PolicyEngine.Decide(input).Reasons[0].Message);
    }

    [Theory]
    [InlineData("boom", "Verification did not complete: boom.")]
    [InlineData("boom.", "Verification did not complete: boom.")]
    public void Decide_VerificationError_EndsWithExactlyOnePeriod(string error, string expected)
    {
        var v = new VerificationOutcome(VerificationStatus.Failed, new VerificationResult([]), [], [], error);

        Assert.Equal(expected, PolicyEngine.Decide(GoodInput() with { Verification = v }).Reasons[0].Message);
    }

    [Fact]
    public void Decide_VerificationFailedWithoutError_UsesUnknownErrorText()
    {
        var v = new VerificationOutcome(VerificationStatus.Failed, new VerificationResult([]), [], [], null);

        Assert.Equal("Verification did not complete: unknown error.",
            PolicyEngine.Decide(GoodInput() with { Verification = v }).Reasons[0].Message);
    }

    [Fact]
    public void Decide_VerificationNull_IsVerificationIncomplete() =>
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { Verification = null }), ReasonCode.VerificationIncomplete);

    [Fact]
    public void Decide_VerificationFailed_IsVerificationIncompleteWithoutRepeatingTheFailureIssue()
    {
        var v = new VerificationOutcome(VerificationStatus.Failed,
            WithIssues(new VerificationIssue("verification", "did not complete", IssueSeverity.Error, IssueSource.Model)).Result,
            [], [], "boom");
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { Verification = v }), ReasonCode.VerificationIncomplete);
    }

    [Fact]
    public void Decide_VerificationCostCapReached_IsCostCapReached()
    {
        var v = new VerificationOutcome(VerificationStatus.CostCapReached,
            WithIssues(new VerificationIssue("verification", "cap", IssueSeverity.Error, IssueSource.Model)).Result,
            [], [], "cap");
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { Verification = v }), ReasonCode.CostCapReached);
    }

    [Fact]
    public void Decide_FailedVerificationWithModelMismatch_KeepsMismatchReason()
    {
        var v = new VerificationOutcome(VerificationStatus.Failed,
            WithIssues(
                new VerificationIssue("total", "differs", IssueSeverity.Error, IssueSource.Model),
                new VerificationIssue("verification", "did not complete", IssueSeverity.Error, IssueSource.Model)).Result,
            [], [], "boom");
        var codes = PolicyEngine.Decide(GoodInput() with { Verification = v }).Reasons.Select(r => r.Code).ToList();
        Assert.Equal([ReasonCode.VerificationIncomplete, ReasonCode.ExtractionMismatch], codes);
    }

    [Fact]
    public void Decide_RulesErrorIssue_IsDocumentProblem()
    {
        var v = WithIssues(new VerificationIssue("invoice_number", "missing", IssueSeverity.Error));
        var d = PolicyEngine.Decide(GoodInput() with { Verification = v });
        AssertSingleReason(d, ReasonCode.DocumentProblem);
        Assert.Contains("invoice_number", d.Reasons[0].Message);
    }

    [Fact]
    public void Decide_ModelErrorIssue_IsExtractionMismatch()
    {
        var v = WithIssues(new VerificationIssue("total", "differs", IssueSeverity.Error, IssueSource.Model));
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { Verification = v }), ReasonCode.ExtractionMismatch);
    }

    [Theory]
    [InlineData(IssueSeverity.Warning)]
    [InlineData(IssueSeverity.Info)]
    public void Decide_WarningOrInfoIssue_DoesNotEscalate(IssueSeverity severity)
    {
        var v = WithIssues(new VerificationIssue("invoice_date", "missing", severity));
        Assert.Equal(DecisionOutcome.AutoApproved, PolicyEngine.Decide(GoodInput() with { Verification = v }).Outcome);
    }

    [Fact]
    public void Decide_UnknownVendor_Escalates()
    {
        var d = PolicyEngine.Decide(GoodInput() with { Vendor = null });
        Assert.Equal([ReasonCode.UnknownVendor], d.Reasons.Select(r => r.Code));
    }

    [Fact]
    public void Decide_UnapprovedVendor_Escalates() =>
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { Vendor = Acme with { IsApproved = false } }),
            ReasonCode.VendorNotApproved);

    [Fact]
    public void Decide_VatIdsDifferOnlyInFormatting_Approves()
    {
        var d = PolicyEngine.Decide(WithInvoice(GoodInvoice(vat: "BE-0123 456.789")));
        Assert.Equal(DecisionOutcome.AutoApproved, d.Outcome);
    }

    [Fact]
    public void Decide_VatIdsDiffer_IsVendorMismatch() =>
        AssertSingleReason(PolicyEngine.Decide(WithInvoice(GoodInvoice(vat: "BE9999999999"))), ReasonCode.VendorMismatch);

    [Fact]
    public void Decide_InvoiceHasNoVatIdButVendorHasOne_IsVendorMismatch() =>
        AssertSingleReason(PolicyEngine.Decide(WithInvoice(GoodInvoice(vat: null))), ReasonCode.VendorMismatch);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("---")]
    [InlineData(" . - / ")]
    public void Decide_InvoiceVatIdBlankOrNoAlphanumerics_IsVendorMismatch(string vat) =>
        AssertSingleReason(PolicyEngine.Decide(WithInvoice(GoodInvoice(vat: vat))), ReasonCode.VendorMismatch);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("---")]
    public void Decide_BothVatIdsMissing_DoesNotMismatch(string? vendorVat)
    {
        var input = WithInvoice(GoodInvoice(vat: null)) with { Vendor = Acme with { VatId = vendorVat } };
        Assert.Equal(DecisionOutcome.AutoApproved, PolicyEngine.Decide(input).Outcome);
    }

    [Theory]
    [InlineData("---")]
    [InlineData("   ")]
    public void Decide_VendorVatIdHasNoAlphanumericsAndInvoiceHasVat_DoesNotMismatch(string vendorVat)
    {
        var input = GoodInput() with { Vendor = Acme with { VatId = vendorVat } };
        Assert.Equal(DecisionOutcome.AutoApproved, PolicyEngine.Decide(input).Outcome);
    }

    [Fact]
    public void Decide_InvoiceHasNoVatId_AddsExactlyOneVendorMismatchReason()
    {
        var d = PolicyEngine.Decide(WithInvoice(GoodInvoice(vat: "---")));
        Assert.Equal(1, d.Reasons.Count(r => r.Code == ReasonCode.VendorMismatch));
    }

    [Fact]
    public void Decide_VendorHasNoVatId_DoesNotMismatch() =>
        Assert.Equal(DecisionOutcome.AutoApproved,
            PolicyEngine.Decide(GoodInput() with { Vendor = Acme with { VatId = null } }).Outcome);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Decide_BlankPoNumber_IsMissingPoNumber(string? po) =>
        AssertSingleReason(PolicyEngine.Decide(WithInvoice(GoodInvoice(po: po)) with { PurchaseOrder = null }),
            ReasonCode.MissingPoNumber);

    [Fact]
    public void Decide_PoNotFound_IsUnknownPo() =>
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { PurchaseOrder = null }), ReasonCode.UnknownPo);

    [Fact]
    public void Decide_PoOfAnotherVendor_IsVendorMismatch() =>
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { PurchaseOrder = Po(vendorId: "V2") }),
            ReasonCode.VendorMismatch);

    [Fact]
    public void Decide_PoVendorIdDiffersInCase_IsVendorMismatch() =>
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { PurchaseOrder = Po(vendorId: "v1") }),
            ReasonCode.VendorMismatch);

    [Fact]
    public void Decide_TotalCurrencyDiffersFromPo_IsCurrencyMismatch()
    {
        var d = PolicyEngine.Decide(WithInvoice(GoodInvoice(total: new Money(121m, "USD"))) with
        {
            AutoApproveLimit = new Money(1000m, "USD"),
        });
        AssertSingleReason(d, ReasonCode.CurrencyMismatch);
    }

    [Fact]
    public void Decide_CurrencyMismatchWithHugeAmount_DoesNotAlsoReportOverPoTotal()
    {
        var d = PolicyEngine.Decide(WithInvoice(GoodInvoice(total: new Money(9999m, "USD"))) with
        {
            AutoApproveLimit = new Money(100000m, "USD"),
        });
        Assert.DoesNotContain(d.Reasons, r => r.Code == ReasonCode.OverPoTotal);
    }

    [Fact]
    public void Decide_TotalAbovePoApprovedTotal_IsOverPoTotal() =>
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { PurchaseOrder = Po(approved: 121.00m - 0.01m) }),
            ReasonCode.OverPoTotal);

    [Fact]
    public void Decide_TotalEqualToPoApprovedTotal_Approves() =>
        Assert.Equal(DecisionOutcome.AutoApproved,
            PolicyEngine.Decide(GoodInput() with { PurchaseOrder = Po(approved: 121m) }).Outcome);

    [Fact]
    public void Decide_NoAutoApproveLimit_IsNoApprovalLimit() =>
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { AutoApproveLimit = null }), ReasonCode.NoApprovalLimit);

    [Fact]
    public void Decide_LimitInOtherCurrency_IsNoApprovalLimit() =>
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { AutoApproveLimit = new Money(1000m, "USD") }),
            ReasonCode.NoApprovalLimit);

    [Fact]
    public void Decide_TotalAboveLimit_IsOverApprovalLimit() =>
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { AutoApproveLimit = Eur(120.99m) }),
            ReasonCode.OverApprovalLimit);

    [Fact]
    public void Decide_TotalEqualToLimit_Approves() =>
        Assert.Equal(DecisionOutcome.AutoApproved,
            PolicyEngine.Decide(GoodInput() with { AutoApproveLimit = Eur(121m) }).Outcome);

    [Fact]
    public void Decide_MissingTotal_AddsNoAmountReasons()
    {
        var invoice = GoodInvoice() with { Total = null };
        var d = PolicyEngine.Decide(WithInvoice(invoice) with { AutoApproveLimit = null });
        Assert.Empty(d.Reasons);
    }

    [Fact]
    public void Decide_MissingTotalWithVerifierDocumentProblem_EscalatesAsDocumentProblem()
    {
        var invoice = GoodInvoice() with { Total = null };
        var v = WithIssues(new VerificationIssue("total", "missing", IssueSeverity.Error));
        var d = PolicyEngine.Decide(WithInvoice(invoice) with { Verification = v });
        AssertSingleReason(d, ReasonCode.DocumentProblem);
    }

    [Fact]
    public void Decide_DuplicateInvoice_Escalates() =>
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { IsDuplicate = true }), ReasonCode.DuplicateInvoice);

    [Fact]
    public void Decide_SeveralRulesFail_ReportsEachOnce()
    {
        var d = PolicyEngine.Decide(GoodInput() with
        {
            Vendor = null,
            PurchaseOrder = null,
            AutoApproveLimit = Eur(10m),
            IsDuplicate = true,
        });
        Assert.Equal(
            [ReasonCode.UnknownVendor, ReasonCode.UnknownPo, ReasonCode.OverApprovalLimit, ReasonCode.DuplicateInvoice],
            d.Reasons.Select(r => r.Code));
    }

    [Fact]
    public void Escalate_CodeAndMessage_GivesSingleReasonEscalation()
    {
        var d = PolicyEngine.Escalate(ReasonCode.ProcessingError, "boom");
        Assert.Equal(DecisionOutcome.Escalated, d.Outcome);
        Assert.Equal(new DecisionReason(ReasonCode.ProcessingError, "boom"), Assert.Single(d.Reasons));
    }

    [Fact]
    public void Escalate_OnApproval_BecomesEscalationWithNewReason()
    {
        var d = PolicyEngine.Escalate(new Decision(DecisionOutcome.AutoApproved, []), ReasonCode.DecisionNotRecorded, "x");
        Assert.Equal(DecisionOutcome.Escalated, d.Outcome);
        Assert.Equal(ReasonCode.DecisionNotRecorded, Assert.Single(d.Reasons).Code);
    }

    [Fact]
    public void Escalate_OnEscalation_KeepsExistingReasonsAndAppends()
    {
        var existing = new Decision(DecisionOutcome.Escalated, [new(ReasonCode.UnknownPo, "a")]);
        var d = PolicyEngine.Escalate(existing, ReasonCode.DecisionNotRecorded, "b");
        Assert.Equal([ReasonCode.UnknownPo, ReasonCode.DecisionNotRecorded], d.Reasons.Select(r => r.Code));
    }

    [Fact]
    public void Escalate_NullDecision_Throws() =>
        Assert.Throws<ArgumentNullException>(() => PolicyEngine.Escalate(null!, ReasonCode.ProcessingError, "x"));

    [Fact]
    public void Decide_ExtractionDailyLimitReached_UsesDailyLimitReason()
    {
        var input = GoodInput() with { Extraction = ExtractionResult.Fail(ExtractionStatus.DailyLimitReached, "limit") };
        var d = PolicyEngine.Decide(input);
        AssertSingleReason(d, ReasonCode.DailyLimitReached);
        Assert.Contains("limit", d.Reasons[0].Message);
    }

    [Fact]
    public void Decide_VerificationDailyLimitReached_IsDailyLimitReached()
    {
        var v = new VerificationOutcome(VerificationStatus.DailyLimitReached,
            WithIssues(new VerificationIssue("verification", "limit", IssueSeverity.Error, IssueSource.Model)).Result,
            [], [], "limit");
        AssertSingleReason(PolicyEngine.Decide(GoodInput() with { Verification = v }), ReasonCode.DailyLimitReached);
    }
}
