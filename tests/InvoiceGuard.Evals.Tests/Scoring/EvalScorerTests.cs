using InvoiceGuard.Core.Domain;
using InvoiceGuard.Core.Extraction;
using InvoiceGuard.Core.Pipeline;
using InvoiceGuard.Evals.Scoring;

namespace InvoiceGuard.Evals.Tests.Scoring;

public class EvalScorerTests
{
    private static Money Eur(decimal amount) => new(amount, "EUR");

    private static LineItem Line(string desc = "Widget", decimal qty = 2m, decimal price = 100m, decimal tax = 21m, decimal total = 200m) =>
        new(desc, qty, Eur(price), tax, Eur(total));

    private static Invoice Sample(params LineItem[] lines) => new(
        "INV-1", new DateOnly(2026, 1, 5), new DateOnly(2026, 2, 5), "Acme NV", "BE0123456789", "PO-1", "EUR",
        lines.Length == 0 ? [Line()] : lines, Eur(2000m), Eur(420m), Eur(2420m));

    private static Decision Approved => new(DecisionOutcome.AutoApproved, []);

    private static Decision Escalated(params ReasonCode[] codes) =>
        new(DecisionOutcome.Escalated, [.. codes.Select(c => new DecisionReason(c, "x"))]);

    private static PipelineResult Result(Invoice? invoice, Decision? decision = null, decimal cost = 0m) => new(
        "run", "f.pdf",
        invoice is null
            ? ExtractionResult.Fail(ExtractionStatus.Failed, "boom")
            : new ExtractionResult(ExtractionStatus.Succeeded, invoice, [], null),
        null, false, null, decision ?? Approved, null, cost);

    private static IReadOnlyList<FieldCheck> Compare(Invoice e, Invoice? a) => EvalScorer.CompareInvoices(e, a);

    private static FieldCheck Get(IReadOnlyList<FieldCheck> checks, string field) => checks.Single(c => c.Field == field);

    [Fact]
    public void CompareInvoices_IdenticalInvoices_AllChecksCorrect()
    {
        var checks = Compare(Sample(), Sample());
        Assert.Equal(15, checks.Count);
        Assert.All(checks, c => Assert.True(c.Correct, c.Field));
    }

    [Fact]
    public void CompareInvoices_FieldOrder_HeaderThenLineFields() =>
        Assert.Equal(
            ["invoiceNumber", "invoiceDate", "dueDate", "vendorName", "vendorVatId", "poNumber", "currency", "subtotal", "taxTotal", "total",
             "lineItems[0].description", "lineItems[0].quantity", "lineItems[0].unitPrice", "lineItems[0].taxRatePercent", "lineItems[0].lineTotal"],
            Compare(Sample(), Sample()).Select(c => c.Field));

    [Fact]
    public void CompareInvoices_TextDiffersByCaseAndWhitespace_IsCorrect()
    {
        var actual = Sample() with { InvoiceNumber = " inv-1 ", VendorName = "ACME   NV", PoNumber = "po-1", Currency = "eur" };
        var checks = Compare(Sample(), actual);
        Assert.All(checks, c => Assert.True(c.Correct, c.Field));
    }

    [Fact]
    public void CompareInvoices_DescriptionDiffersByCaseAndWhitespace_IsCorrect()
    {
        var actual = Sample(Line(desc: "  WIDGET\t "));
        Assert.True(Get(Compare(Sample(), actual), "lineItems[0].description").Correct);
    }

    [Fact]
    public void CompareInvoices_TextDiffersInContent_IsWrong() =>
        Assert.False(Get(Compare(Sample(), Sample() with { VendorName = "Other BV" }), "vendorName").Correct);

    [Fact]
    public void CompareInvoices_ExpectedNullActualBlank_IsCorrect() =>
        Assert.True(Get(Compare(Sample() with { PoNumber = null }, Sample() with { PoNumber = "  " }), "poNumber").Correct);

    [Fact]
    public void CompareInvoices_ExpectedNullActualGuessed_IsWrong() =>
        Assert.False(Get(Compare(Sample() with { PoNumber = null }, Sample() with { PoNumber = "PO-9" }), "poNumber").Correct);

    [Fact]
    public void CompareInvoices_ExpectedValueActualNull_IsWrong() =>
        Assert.False(Get(Compare(Sample(), Sample() with { PoNumber = null }), "poNumber").Correct);

    [Fact]
    public void CompareInvoices_VatIdDiffersByFormatting_IsCorrect() =>
        Assert.True(Get(
            Compare(Sample() with { VendorVatId = "XX 0123 456 789" }, Sample() with { VendorVatId = "xx0123456789" }),
            "vendorVatId").Correct);

    [Fact]
    public void CompareInvoices_VatIdDiffersInDigits_IsWrong() =>
        Assert.False(Get(Compare(Sample(), Sample() with { VendorVatId = "BE0123456780" }), "vendorVatId").Correct);

    [Fact]
    public void CompareInvoices_VatIdExpectedNullActualGuessed_IsWrong() =>
        Assert.False(Get(Compare(Sample() with { VendorVatId = null }, Sample()), "vendorVatId").Correct);

    [Fact]
    public void CompareInvoices_DateDiffers_IsWrongAndFormatted()
    {
        var c = Get(Compare(Sample(), Sample() with { InvoiceDate = new DateOnly(2026, 1, 6) }), "invoiceDate");
        Assert.False(c.Correct);
        Assert.Equal("2026-01-05", c.Expected);
        Assert.Equal("2026-01-06", c.Actual);
    }

    [Fact]
    public void CompareInvoices_DueDateExpectedNullActualSet_IsWrong() =>
        Assert.False(Get(Compare(Sample() with { DueDate = null }, Sample()), "dueDate").Correct);

    [Fact]
    public void CompareInvoices_BothDatesNull_IsCorrect() =>
        Assert.True(Get(Compare(Sample() with { DueDate = null }, Sample() with { DueDate = null }), "dueDate").Correct);

    [Fact]
    public void CompareInvoices_MoneyDiffersByScale_IsCorrect() =>
        Assert.True(Get(Compare(Sample(), Sample() with { Total = Eur(2420.00m) }), "total").Correct);

    [Fact]
    public void CompareInvoices_MoneyRightAmountWrongCurrency_IsWrong() =>
        Assert.False(Get(Compare(Sample(), Sample() with { Total = new Money(2420m, "USD") }), "total").Correct);

    [Fact]
    public void CompareInvoices_MoneyCurrencyDiffersByCase_IsCorrect() =>
        Assert.True(Get(Compare(Sample(), Sample() with { Total = new Money(2420m, "eur") }), "total").Correct);

    [Fact]
    public void CompareInvoices_MoneyOffByACent_IsWrong() =>
        Assert.False(Get(Compare(Sample(), Sample() with { Total = Eur(2420.01m) }), "total").Correct);

    [Fact]
    public void CompareInvoices_MoneyBothNull_IsCorrect() =>
        Assert.True(Get(Compare(Sample() with { TaxTotal = null }, Sample() with { TaxTotal = null }), "taxTotal").Correct);

    [Fact]
    public void CompareInvoices_MoneyExpectedNullActualGuessed_IsWrong() =>
        Assert.False(Get(Compare(Sample() with { TaxTotal = null }, Sample()), "taxTotal").Correct);

    [Fact]
    public void CompareInvoices_MoneyExpectedValueActualNull_IsWrong() =>
        Assert.False(Get(Compare(Sample(), Sample() with { TaxTotal = null }), "taxTotal").Correct);

    [Fact]
    public void CompareInvoices_MoneyFormatting_UsesInvariantCurrencyThenAmount()
    {
        var c = Get(Compare(Sample(), Sample() with { Total = Eur(2420.50m) }), "total");
        Assert.Equal("EUR 2420", c.Expected);
        Assert.Equal("EUR 2420.50", c.Actual);
    }

    [Fact]
    public void CompareInvoices_MoneyExpectedWithTwoDecimals_FormatsWithTwoDecimals()
    {
        var c = Get(Compare(Sample() with { Total = Eur(2420.00m) }, Sample()), "total");
        Assert.Equal("EUR 2420.00", c.Expected);
    }

    [Fact]
    public void CompareInvoices_QuantityDiffers_IsWrong() =>
        Assert.False(Get(Compare(Sample(), Sample(Line(qty: 3m))), "lineItems[0].quantity").Correct);

    [Fact]
    public void CompareInvoices_QuantityScaleDiffers_IsCorrect() =>
        Assert.True(Get(Compare(Sample(), Sample(Line(qty: 2.00m))), "lineItems[0].quantity").Correct);

    [Fact]
    public void CompareInvoices_TaxRateDiffers_IsWrong() =>
        Assert.False(Get(Compare(Sample(), Sample(Line(tax: 6m))), "lineItems[0].taxRatePercent").Correct);

    [Fact]
    public void CompareInvoices_LineQuantityExpectedNullActualGuessed_IsWrong()
    {
        var expected = Sample(Line() with { Quantity = null });
        Assert.False(Get(Compare(expected, Sample()), "lineItems[0].quantity").Correct);
    }

    [Fact]
    public void CompareInvoices_LineTotalWrongCurrency_IsWrong()
    {
        var actual = Sample(Line() with { LineTotal = new Money(200m, "USD") });
        Assert.False(Get(Compare(Sample(), actual), "lineItems[0].lineTotal").Correct);
    }

    [Fact]
    public void CompareInvoices_ActualNull_EveryFieldWrongAndNotExtracted()
    {
        var checks = Compare(Sample(), null);
        Assert.Equal(15, checks.Count);
        Assert.All(checks, c =>
        {
            Assert.False(c.Correct, c.Field);
            Assert.Equal("(not extracted)", c.Actual);
        });
    }

    [Fact]
    public void CompareInvoices_ActualNullAndExpectedAllNull_StillWrong()
    {
        var empty = new Invoice(null, null, null, null, null, null, null, [], null, null, null);
        var checks = Compare(empty, null);
        Assert.Equal(10, checks.Count);
        Assert.All(checks, c => Assert.False(c.Correct, c.Field));
    }

    [Fact]
    public void CompareInvoices_ActualNullWithTwoExpectedLines_CountsTenLineChecks() =>
        Assert.Equal(20, Compare(Sample(Line(), Line()), null).Count);

    [Fact]
    public void CompareInvoices_ActualLineMissing_ItsFiveChecksAreWrong()
    {
        var checks = Compare(Sample(Line(), Line("Gadget")), Sample(Line()));
        Assert.Equal(20, checks.Count);
        var second = checks.Where(c => c.Field.StartsWith("lineItems[1].", StringComparison.Ordinal)).ToList();
        Assert.Equal(5, second.Count);
        Assert.All(second, c => Assert.False(c.Correct, c.Field));
        Assert.All(checks.Take(15), c => Assert.True(c.Correct, c.Field));
    }

    [Fact]
    public void CompareInvoices_ExtraActualLine_AddsFiveWrongChecks()
    {
        var checks = Compare(Sample(Line()), Sample(Line(), Line("Extra")));
        Assert.Equal(20, checks.Count);
        var extra = checks.Skip(15).ToList();
        Assert.Equal(5, extra.Count);
        Assert.All(extra, c => Assert.False(c.Correct));
    }

    [Fact]
    public void CompareInvoices_NoLinesEitherSide_OnlyHeaderChecks()
    {
        var e = Sample() with { LineItems = [] };
        Assert.Equal(10, Compare(e, e).Count);
    }

    [Fact]
    public void CompareInvoices_LinesSwapped_MatchedByIndexSoWrong()
    {
        var checks = Compare(Sample(Line("A"), Line("B")), Sample(Line("B"), Line("A")));
        Assert.False(Get(checks, "lineItems[0].description").Correct);
        Assert.False(Get(checks, "lineItems[1].description").Correct);
    }

    [Fact]
    public void CompareInvoices_NullExpected_Throws() =>
        Assert.Throws<ArgumentNullException>(() => EvalScorer.CompareInvoices(null!, Sample()));

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   \t ", null)]
    [InlineData("  a   b\t\nc ", "a b c")]
    [InlineData("Keep Case", "Keep Case")]
    public void NormaliseText_Input_ReturnsTrimmedCollapsedOrNull(string? input, string? expected) =>
        Assert.Equal(expected, EvalScorer.NormaliseText(input));

    [Fact]
    public void Score_MatchingResult_CopiesFileDecisionAndCost()
    {
        var expectation = new EvalExpectation("a.pdf", DecisionOutcome.AutoApproved, [], Sample());
        var score = EvalScorer.Score(expectation, Result(Sample(), cost: 0.0123m));
        Assert.Equal("a.pdf", score.File);
        Assert.Equal(15, score.FieldsCorrect);
        Assert.True(score.DecisionCorrect);
        Assert.True(score.ReasonsCorrect);
        Assert.Equal(0.0123m, score.CostUsd);
    }

    [Fact]
    public void Score_FailedExtraction_AllFieldsWrong()
    {
        var expectation = new EvalExpectation("a.pdf", DecisionOutcome.Escalated, [ReasonCode.ExtractionFailed], Sample());
        var score = EvalScorer.Score(expectation, Result(null, Escalated(ReasonCode.ExtractionFailed)));
        Assert.Equal(0, score.FieldsCorrect);
        Assert.Equal(15, score.Fields.Count);
        Assert.True(score.ReasonsCorrect);
    }

    [Fact]
    public void Score_DuplicateReasonCodes_CountOnce()
    {
        var expectation = new EvalExpectation("a.pdf", DecisionOutcome.Escalated, [ReasonCode.UnknownPo], Sample());
        var score = EvalScorer.Score(expectation,
            Result(Sample(), Escalated(ReasonCode.UnknownPo, ReasonCode.UnknownPo)));
        Assert.Equal([ReasonCode.UnknownPo], score.ActualReasons);
        Assert.True(score.ReasonsCorrect);
    }

    [Fact]
    public void Score_ReasonOrderDiffers_ReasonsStillCorrect()
    {
        var expectation = new EvalExpectation("a.pdf", DecisionOutcome.Escalated,
            [ReasonCode.UnknownPo, ReasonCode.CurrencyMismatch], Sample());
        var score = EvalScorer.Score(expectation,
            Result(Sample(), Escalated(ReasonCode.CurrencyMismatch, ReasonCode.UnknownPo)));
        Assert.True(score.ReasonsCorrect);
    }

    [Fact]
    public void Score_ExtraReasonCode_ReasonsWrongButDecisionRight()
    {
        var expectation = new EvalExpectation("a.pdf", DecisionOutcome.Escalated, [ReasonCode.UnknownPo], Sample());
        var score = EvalScorer.Score(expectation,
            Result(Sample(), Escalated(ReasonCode.UnknownPo, ReasonCode.CurrencyMismatch)));
        Assert.True(score.DecisionCorrect);
        Assert.False(score.ReasonsCorrect);
    }

    [Fact]
    public void Score_MissingReasonCode_ReasonsWrong()
    {
        var expectation = new EvalExpectation("a.pdf", DecisionOutcome.Escalated,
            [ReasonCode.UnknownPo, ReasonCode.CurrencyMismatch], Sample());
        var score = EvalScorer.Score(expectation, Result(Sample(), Escalated(ReasonCode.UnknownPo)));
        Assert.False(score.ReasonsCorrect);
    }

    [Fact]
    public void Score_WrongOutcome_DecisionAndReasonsWrongEvenWithEmptyReasons()
    {
        var expectation = new EvalExpectation("a.pdf", DecisionOutcome.Escalated, [], Sample());
        var score = EvalScorer.Score(expectation, Result(Sample(), Approved));
        Assert.False(score.DecisionCorrect);
        Assert.False(score.ReasonsCorrect);
    }

    [Fact]
    public void Score_NullArguments_Throw()
    {
        var expectation = new EvalExpectation("a.pdf", DecisionOutcome.AutoApproved, [], Sample());
        Assert.Throws<ArgumentNullException>(() => EvalScorer.Score(null!, Result(Sample())));
        Assert.Throws<ArgumentNullException>(() => EvalScorer.Score(expectation, null!));
    }

    [Fact]
    public void Summary_From_SumsAcrossCases()
    {
        var good = EvalScorer.Score(new("a", DecisionOutcome.AutoApproved, [], Sample()), Result(Sample(), cost: 0.25m));
        var bad = EvalScorer.Score(new("b", DecisionOutcome.AutoApproved, [], Sample()),
            Result(Sample() with { InvoiceNumber = "X" }, Escalated(ReasonCode.UnknownPo), 0.5m));
        var s = EvalSummary.From([good, bad]);
        Assert.Equal(2, s.Cases);
        Assert.Equal(29, s.FieldsCorrect);
        Assert.Equal(30, s.FieldsTotal);
        Assert.Equal(1, s.DecisionsCorrect);
        Assert.Equal(1, s.ReasonsCorrect);
        Assert.Equal(0.75m, s.CostUsd);
        Assert.Equal(29m / 30m, s.FieldAccuracy);
    }

    [Fact]
    public void Summary_From_Empty_AccuracyIsZero()
    {
        var s = EvalSummary.From([]);
        Assert.Equal(0, s.Cases);
        Assert.Equal(0m, s.FieldAccuracy);
    }

    [Fact]
    public void Summary_From_Null_Throws() =>
        Assert.Throws<ArgumentNullException>(() => EvalSummary.From(null!));
}
