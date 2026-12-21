using InvoiceGuard.Core.Domain;
using InvoiceGuard.Core.Verification;

namespace InvoiceGuard.Core.Tests.Verification;

public class DeterministicChecksTests
{
    private static Money M(string cur, decimal amount = 1m) => new(amount, cur);

    private static Invoice Inv(string? currency, Money? subtotal = null, Money? tax = null, Money? total = null,
        params LineItem[] lines) =>
        new(null, null, null, null, null, null, currency, lines, subtotal, tax, total);

    private static LineItem Line(Money? unit = null, Money? lineTotal = null) => new(null, null, unit, null, lineTotal);

    [Fact]
    public void CurrencyConsistency_NoAmounts_ReturnsEmpty() =>
        Assert.Empty(DeterministicChecks.CurrencyConsistency(Inv("EUR")));

    [Fact]
    public void CurrencyConsistency_NoAmountsAndNoCurrency_ReturnsEmpty() =>
        Assert.Empty(DeterministicChecks.CurrencyConsistency(Inv(null)));

    [Fact]
    public void CurrencyConsistency_AllMatching_ReturnsEmpty()
    {
        var inv = Inv("EUR", M("EUR"), M("EUR"), M("EUR"), Line(M("EUR"), M("EUR")));
        Assert.Empty(DeterministicChecks.CurrencyConsistency(inv));
    }

    [Fact]
    public void CurrencyConsistency_NullMoneyFields_AreIgnored() =>
        Assert.Empty(DeterministicChecks.CurrencyConsistency(Inv("EUR", null, null, M("EUR"), Line(), Line(null, M("EUR")))));

    [Theory]
    [InlineData("subtotal")]
    [InlineData("tax_total")]
    [InlineData("total")]
    public void CurrencyConsistency_HeaderAmountMismatch_ReportsOneErrorNamingField(string field)
    {
        var inv = Inv("EUR",
            field == "subtotal" ? M("USD") : M("EUR"),
            field == "tax_total" ? M("USD") : M("EUR"),
            field == "total" ? M("USD") : M("EUR"));

        var issue = Assert.Single(DeterministicChecks.CurrencyConsistency(inv));
        Assert.Equal(field, issue.Field);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
    }

    [Fact]
    public void CurrencyConsistency_LineMismatches_UseZeroBasedIndexedFieldNames()
    {
        var inv = Inv("EUR", null, null, null,
            Line(M("EUR"), M("EUR")),
            Line(M("USD"), M("EUR")),
            Line(M("EUR"), M("GBP")));

        var fields = DeterministicChecks.CurrencyConsistency(inv).Select(i => i.Field).ToList();

        Assert.Equal(["line_items[1].unit_price", "line_items[2].line_total"], fields);
    }

    [Fact]
    public void CurrencyConsistency_MultipleMismatches_ReportsEachAsError()
    {
        var inv = Inv("EUR", M("USD"), M("GBP"), M("EUR"), Line(M("USD"), M("USD")));

        var issues = DeterministicChecks.CurrencyConsistency(inv);

        Assert.Equal(4, issues.Count);
        Assert.All(issues, i => Assert.Equal(IssueSeverity.Error, i.Severity));
    }

    [Fact]
    public void CurrencyConsistency_CaseDifference_IsNotAMismatch()
    {
        var inv = Inv("EUR", M("eur"), M("Eur"), M("EUR"), Line(M("eUR"), M("eur")));
        Assert.Empty(DeterministicChecks.CurrencyConsistency(inv));
    }

    [Fact]
    public void CurrencyConsistency_InvoiceCurrencyLowerCase_MatchesUpperCaseAmounts() =>
        Assert.Empty(DeterministicChecks.CurrencyConsistency(Inv("eur", M("EUR"), null, M("EUR"))));

    [Fact]
    public void CurrencyConsistency_NullInvoiceCurrencyAllSame_ReturnsEmpty() =>
        Assert.Empty(DeterministicChecks.CurrencyConsistency(Inv(null, M("USD"), M("USD"), M("usd"), Line(M("USD")))));

    [Fact]
    public void CurrencyConsistency_NullInvoiceCurrency_ComparesAgainstFirstAmountInSubtotalTaxTotalOrder()
    {
        // Subtotal is first, so total's USD is the odd one out, not subtotal's EUR.
        var inv = Inv(null, M("EUR"), null, M("USD"));

        var issue = Assert.Single(DeterministicChecks.CurrencyConsistency(inv));
        Assert.Equal("total", issue.Field);
    }

    [Fact]
    public void CurrencyConsistency_NullInvoiceCurrencyOnlyLines_FirstLineAmountIsReference()
    {
        var inv = Inv(null, null, null, null, Line(M("GBP"), M("EUR")));

        var issue = Assert.Single(DeterministicChecks.CurrencyConsistency(inv));
        Assert.Equal("line_items[0].line_total", issue.Field);
    }

    [Fact]
    public void CurrencyConsistency_NullInvoiceCurrencyTaxBeforeTotal_TaxIsReference()
    {
        var inv = Inv(null, null, M("EUR"), M("USD"));

        var issue = Assert.Single(DeterministicChecks.CurrencyConsistency(inv));
        Assert.Equal("total", issue.Field);
    }

    [Fact]
    public void CurrencyConsistency_InvoiceCurrencySet_AllAmountsDifferentFromItAreFlaggedEvenIfTheyAgreeWithEachOther()
    {
        var inv = Inv("EUR", M("USD"), M("USD"), M("USD"));
        Assert.Equal(3, DeterministicChecks.CurrencyConsistency(inv).Count);
    }
}
