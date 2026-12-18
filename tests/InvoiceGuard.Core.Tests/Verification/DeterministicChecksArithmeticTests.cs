using InvoiceGuard.Core.Verification;

namespace InvoiceGuard.Core.Tests.Verification;

public class DeterministicChecksArithmeticTests
{
    private static Money Eur(decimal a) => new(a, "EUR");

    private static LineItem Line(decimal? qty, Money? unit, Money? total, decimal? rate = null) =>
        new("x", qty, unit, rate, total);

    private static Invoice Inv(Money? subtotal = null, Money? tax = null, Money? total = null,
        params LineItem[] lines) =>
        new("INV-1", new DateOnly(2026, 1, 1), null, "Acme", null, null, "EUR", lines, subtotal, tax, total);

    private static Invoice Blank() =>
        new(null, null, null, null, null, null, null, [], null, null, null);

    // RequiredFields

    [Fact]
    public void RequiredFields_AllPresent_ReturnsEmpty() =>
        Assert.Empty(DeterministicChecks.RequiredFields(Inv(total: Eur(1m))));

    [Fact]
    public void RequiredFields_AllMissing_ReportsFourIssuesWithSeverities()
    {
        var issues = DeterministicChecks.RequiredFields(Blank());
        Assert.Equal(["invoice_number", "vendor_name", "total", "invoice_date"], issues.Select(i => i.Field));
        Assert.Equal(IssueSeverity.Warning, issues.Single(i => i.Field == "invoice_date").Severity);
        Assert.All(issues.Where(i => i.Field != "invoice_date"), i => Assert.Equal(IssueSeverity.Error, i.Severity));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RequiredFields_BlankInvoiceNumber_ReportsError(string number)
    {
        var inv = Inv(total: Eur(1m)) with { InvoiceNumber = number };
        var issue = Assert.Single(DeterministicChecks.RequiredFields(inv));
        Assert.Equal("invoice_number", issue.Field);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\t ")]
    public void RequiredFields_BlankVendorName_ReportsError(string vendor)
    {
        var inv = Inv(total: Eur(1m)) with { VendorName = vendor };
        var issue = Assert.Single(DeterministicChecks.RequiredFields(inv));
        Assert.Equal("vendor_name", issue.Field);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
    }

    [Fact]
    public void RequiredFields_NullInvoiceDateOnly_ReportsWarningNotError()
    {
        var inv = Inv(total: Eur(1m)) with { InvoiceDate = null };
        var issue = Assert.Single(DeterministicChecks.RequiredFields(inv));
        Assert.Equal("invoice_date", issue.Field);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
    }

    // Arithmetic: guards

    [Fact]
    public void Arithmetic_NegativeTolerance_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => DeterministicChecks.Arithmetic(Blank(), -0.01m));

    [Fact]
    public void Arithmetic_EmptyInvoice_ReturnsEmpty() =>
        Assert.Empty(DeterministicChecks.Arithmetic(Blank(), 0.01m));

    // Arithmetic: line total

    [Fact]
    public void Arithmetic_LineTotalMatches_ReturnsEmpty() =>
        Assert.Empty(DeterministicChecks.Arithmetic(Inv(lines: Line(2.5m, Eur(10.10m), Eur(25.25m))), 0m));

    [Fact]
    public void Arithmetic_LineTotalWrong_ReportsErrorOnThatLine()
    {
        var inv = Inv(lines: [Line(1m, Eur(5m), Eur(5m)), Line(3m, Eur(10m), Eur(31m))]);
        var issue = Assert.Single(DeterministicChecks.Arithmetic(inv, 0.01m));
        Assert.Equal("line_items[1].line_total", issue.Field);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
    }

    [Fact]
    public void Arithmetic_LineTotalDiffersExactlyTolerance_ReturnsEmpty() =>
        Assert.Empty(DeterministicChecks.Arithmetic(Inv(lines: Line(1m, Eur(10m), Eur(10.01m))), 0.01m));

    [Fact]
    public void Arithmetic_LineTotalDiffersJustOverTolerance_ReportsError()
    {
        var issue = Assert.Single(DeterministicChecks.Arithmetic(Inv(lines: Line(1m, Eur(10m), Eur(10.02m))), 0.01m));
        Assert.Equal("line_items[0].line_total", issue.Field);
    }

    [Fact]
    public void Arithmetic_ZeroToleranceAndTinyDifference_ReportsError() =>
        Assert.Single(DeterministicChecks.Arithmetic(Inv(lines: Line(3m, Eur(0.1m), Eur(0.31m))), 0m));

    [Theory]
    [MemberData(nameof(LineWithMissingInput))]
    public void Arithmetic_LineInputMissing_SkipsLineCheck(LineItem line) =>
        Assert.Empty(DeterministicChecks.Arithmetic(Inv(lines: line), 0.01m));

    public static TheoryData<LineItem> LineWithMissingInput() => new()
    {
        Line(null, Eur(10m), Eur(99m)),
        Line(2m, null, Eur(99m)),
        Line(2m, Eur(10m), null),
    };

    [Fact]
    public void Arithmetic_LineUnitAndTotalInDifferentCurrencies_SkipsLineCheck() =>
        Assert.Empty(DeterministicChecks.Arithmetic(
            Inv(lines: Line(2m, Eur(10m), new Money(99m, "USD"))), 0.01m));

    [Fact]
    public void Arithmetic_LineCurrencyCaseDiffers_StillComparesAmounts()
    {
        var inv = Inv(lines: Line(2m, Eur(10m), new Money(99m, "eur")));
        Assert.Single(DeterministicChecks.Arithmetic(inv, 0.01m));
    }

    // Arithmetic: subtotal

    [Fact]
    public void Arithmetic_SubtotalMatchesSum_ReturnsEmpty()
    {
        var inv = Inv(subtotal: Eur(30m), lines: [Line(null, null, Eur(10m)), Line(null, null, Eur(20m))]);
        Assert.Empty(DeterministicChecks.Arithmetic(inv, 0.01m));
    }

    [Fact]
    public void Arithmetic_SubtotalWrong_ReportsSubtotalError()
    {
        var inv = Inv(subtotal: Eur(31m), lines: [Line(null, null, Eur(10m)), Line(null, null, Eur(20m))]);
        var issue = Assert.Single(DeterministicChecks.Arithmetic(inv, 0.01m));
        Assert.Equal("subtotal", issue.Field);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
    }

    [Fact]
    public void Arithmetic_SubtotalDiffersExactlyTolerance_ReturnsEmpty()
    {
        var inv = Inv(subtotal: Eur(30.01m), lines: [Line(null, null, Eur(10m)), Line(null, null, Eur(20m))]);
        Assert.Empty(DeterministicChecks.Arithmetic(inv, 0.01m));
    }

    [Fact]
    public void Arithmetic_NoLines_SkipsSubtotalCheck() =>
        Assert.Empty(DeterministicChecks.Arithmetic(Inv(subtotal: Eur(500m)), 0.01m));

    [Fact]
    public void Arithmetic_OneLineWithoutTotal_SkipsSubtotalCheck()
    {
        var inv = Inv(subtotal: Eur(500m), lines: [Line(null, null, Eur(10m)), Line(null, null, null)]);
        Assert.Empty(DeterministicChecks.Arithmetic(inv, 0.01m));
    }

    [Fact]
    public void Arithmetic_LineInOtherCurrencyThanSubtotal_SkipsSubtotalCheck()
    {
        var inv = Inv(subtotal: Eur(500m), lines: [Line(null, null, Eur(10m)), Line(null, null, new Money(20m, "USD"))]);
        Assert.Empty(DeterministicChecks.Arithmetic(inv, 0.01m));
    }

    // Arithmetic: tax

    [Fact]
    public void Arithmetic_TaxMatchesLineVat_ReturnsEmpty()
    {
        var inv = Inv(tax: Eur(23.10m), lines: [Line(null, null, Eur(100m), 21m), Line(null, null, Eur(10m), 21m)]);
        Assert.Empty(DeterministicChecks.Arithmetic(inv, 0.01m));
    }

    [Fact]
    public void Arithmetic_MixedRatesSummed_ReturnsEmpty()
    {
        // 100 * 21% + 50 * 9% = 21 + 4.5
        var inv = Inv(tax: Eur(25.5m), lines: [Line(null, null, Eur(100m), 21m), Line(null, null, Eur(50m), 9m)]);
        Assert.Empty(DeterministicChecks.Arithmetic(inv, 0m));
    }

    [Fact]
    public void Arithmetic_TaxWrong_ReportsTaxTotalError()
    {
        var inv = Inv(tax: Eur(30m), lines: [Line(null, null, Eur(100m), 21m)]);
        var issue = Assert.Single(DeterministicChecks.Arithmetic(inv, 0.01m));
        Assert.Equal("tax_total", issue.Field);
    }

    [Fact]
    public void Arithmetic_TaxDiffersByToleranceTimesLines_ReturnsEmpty()
    {
        var inv = Inv(tax: Eur(25.52m), lines: [Line(null, null, Eur(100m), 21m), Line(null, null, Eur(50m), 9m)]);
        Assert.Empty(DeterministicChecks.Arithmetic(inv, 0.01m));
    }

    [Fact]
    public void Arithmetic_TaxDiffersMoreThanToleranceTimesLines_ReportsError()
    {
        var inv = Inv(tax: Eur(25.53m), lines: [Line(null, null, Eur(100m), 21m), Line(null, null, Eur(50m), 9m)]);
        Assert.Equal("tax_total", Assert.Single(DeterministicChecks.Arithmetic(inv, 0.01m)).Field);
    }

    [Fact]
    public void Arithmetic_OneLineWithoutTaxRate_SkipsTaxCheck()
    {
        var inv = Inv(tax: Eur(999m), lines: [Line(null, null, Eur(100m), 21m), Line(null, null, Eur(50m), null)]);
        Assert.Empty(DeterministicChecks.Arithmetic(inv, 0.01m));
    }

    [Fact]
    public void Arithmetic_LineTotalInOtherCurrencyThanTax_SkipsTaxCheck()
    {
        var inv = Inv(tax: Eur(999m), lines: Line(null, null, new Money(100m, "USD"), 21m));
        Assert.Empty(DeterministicChecks.Arithmetic(inv, 0.01m));
    }

    // Arithmetic: total

    [Fact]
    public void Arithmetic_TotalMatchesSubtotalPlusTax_ReturnsEmpty() =>
        Assert.Empty(DeterministicChecks.Arithmetic(Inv(Eur(100m), Eur(21m), Eur(121m)), 0.01m));

    [Fact]
    public void Arithmetic_TotalWrong_ReportsTotalError()
    {
        var issue = Assert.Single(DeterministicChecks.Arithmetic(Inv(Eur(100m), Eur(21m), Eur(120m)), 0.01m));
        Assert.Equal("total", issue.Field);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
    }

    [Fact]
    public void Arithmetic_TotalDiffersExactlyTolerance_ReturnsEmpty() =>
        Assert.Empty(DeterministicChecks.Arithmetic(Inv(Eur(100m), Eur(21m), Eur(121.01m)), 0.01m));

    [Theory]
    [MemberData(nameof(HeaderWithMissingPart))]
    public void Arithmetic_SubtotalTaxOrTotalMissing_SkipsTotalCheck(Invoice inv) =>
        Assert.Empty(DeterministicChecks.Arithmetic(inv, 0.01m));

    public static TheoryData<Invoice> HeaderWithMissingPart() => new()
    {
        Inv(null, Eur(21m), Eur(999m)),
        Inv(Eur(100m), null, Eur(999m)),
        Inv(Eur(100m), Eur(21m), null),
    };

    [Fact]
    public void Arithmetic_TotalInOtherCurrency_SkipsTotalCheck() =>
        Assert.Empty(DeterministicChecks.Arithmetic(Inv(Eur(100m), Eur(21m), new Money(999m, "USD")), 0.01m));

    [Fact]
    public void Arithmetic_TaxInOtherCurrency_SkipsTotalCheck() =>
        Assert.Empty(DeterministicChecks.Arithmetic(Inv(Eur(100m), new Money(21m, "USD"), Eur(999m)), 0.01m));

    [Fact]
    public void Arithmetic_HeaderCurrencyCaseDiffers_StillComparesTotal() =>
        Assert.Single(DeterministicChecks.Arithmetic(Inv(Eur(100m), new Money(21m, "eur"), new Money(999m, "Eur")), 0.01m));

    [Fact]
    public void Arithmetic_SeveralBrokenAmounts_ReportsEachOnceInOrder()
    {
        var inv = Inv(Eur(1m), Eur(2m), Eur(3.5m), Line(1m, Eur(10m), Eur(11m), 21m));
        var fields = DeterministicChecks.Arithmetic(inv, 0.01m).Select(i => i.Field).ToList();
        Assert.Equal(["line_items[0].line_total", "subtotal", "tax_total", "total"], fields);
    }

    // RunAll

    [Fact]
    public void RunAll_NullInvoice_Throws() =>
        Assert.Throws<ArgumentNullException>(() => DeterministicChecks.RunAll(null!, 0.01m));

    [Fact]
    public void RunAll_NegativeTolerance_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => DeterministicChecks.RunAll(Blank(), -1m));

    [Fact]
    public void RunAll_CleanInvoice_ReturnsEmpty() =>
        Assert.Empty(DeterministicChecks.RunAll(Inv(Eur(100m), Eur(21m), Eur(121m)), 0.01m));

    [Fact]
    public void RunAll_RequiredThenCurrencyIssues_AreInThatOrder()
    {
        var inv = Inv(Eur(100m), Eur(21m), new Money(5m, "USD")) with { InvoiceNumber = null };
        var fields = DeterministicChecks.RunAll(inv, 0.01m).Select(i => i.Field).ToList();
        Assert.Equal(["invoice_number", "total"], fields);
    }

    [Fact]
    public void RunAll_RequiredThenArithmeticIssues_AreInThatOrder()
    {
        var inv = Inv(Eur(100m), Eur(21m), Eur(500m)) with { VendorName = null };
        var issues = DeterministicChecks.RunAll(inv, 0.01m);
        Assert.Equal(["vendor_name", "total"], issues.Select(i => i.Field));
        Assert.StartsWith("Printed", issues[1].Message);
    }
}
