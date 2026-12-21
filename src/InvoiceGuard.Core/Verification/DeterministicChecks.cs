using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.Verification;

/// <summary>
/// Plain-code checks on an extracted invoice. These run before the verifier's model pass. An Error issue
/// means the invoice can't be auto-approved.
/// </summary>
public static class DeterministicChecks
{
    /// <summary>Runs every check in a fixed order.</summary>
    /// <param name="tolerance">Allowed difference between a printed and a computed amount (config <c>AmountTolerance</c>).</param>
    public static IReadOnlyList<VerificationIssue> RunAll(Invoice invoice, decimal tolerance)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);
        return
        [
            .. RequiredFields(invoice), .. CurrencyConsistency(invoice), .. ArithmeticCoverage(invoice),
            .. Arithmetic(invoice, tolerance),
        ];
    }

    /// <summary>
    /// The fields an approval can't do without. A missing one is an Error: the extractor reports null when the
    /// document doesn't show a field, and nothing may fill it in.
    /// </summary>
    public static IReadOnlyList<VerificationIssue> RequiredFields(Invoice invoice)
    {
        var issues = new List<VerificationIssue>();
        if (string.IsNullOrWhiteSpace(invoice.InvoiceNumber))
            issues.Add(new("invoice_number", "The invoice number is missing.", IssueSeverity.Error));
        if (string.IsNullOrWhiteSpace(invoice.VendorName))
            issues.Add(new("vendor_name", "The vendor name is missing.", IssueSeverity.Error));
        if (invoice.Total is null)
            issues.Add(new("total", "The invoice total is missing.", IssueSeverity.Error));
        if (invoice.InvoiceDate is null)
            issues.Add(new("invoice_date", "The invoice date is missing.", IssueSeverity.Warning));
        return issues;
    }

    /// <summary>
    /// Every amount must use the invoice currency. If the invoice states no currency, all amounts must still
    /// agree with each other. A mismatch is an Error: limits and PO matching compare numbers, and an EUR
    /// amount must never be compared with a USD one as if they were the same.
    /// </summary>
    public static IReadOnlyList<VerificationIssue> CurrencyConsistency(Invoice invoice)
    {
        var amounts = new List<(string Field, Money Money)>();
        void Add(string field, Money? money)
        {
            if (money is not null) amounts.Add((field, money));
        }

        Add("subtotal", invoice.Subtotal);
        Add("tax_total", invoice.TaxTotal);
        Add("total", invoice.Total);
        for (var i = 0; i < invoice.LineItems.Count; i++)
        {
            Add($"line_items[{i}].unit_price", invoice.LineItems[i].UnitPrice);
            Add($"line_items[{i}].line_total", invoice.LineItems[i].LineTotal);
        }

        var expected = invoice.Currency ?? amounts.FirstOrDefault().Money?.Currency;
        if (expected is null)
            return [];

        var source = invoice.Currency is null ? $"the first amount ({expected})" : $"the invoice currency ({expected})";
        return amounts
            .Where(a => !string.Equals(a.Money.Currency, expected, StringComparison.OrdinalIgnoreCase))
            .Select(a => new VerificationIssue(
                a.Field,
                $"Amount {a.Money} doesn't match {source}.",
                IssueSeverity.Error))
            .ToList();
    }

    /// <summary>
    /// Recomputes what the invoice prints: quantity x unit price per line, the sum of line totals against the
    /// subtotal, line VAT against the tax total, and subtotal + tax against the total. Line totals are taken as
    /// net amounts. A check runs only when every amount it needs is present and in one currency; a missing
    /// value or a currency mismatch is reported by the other checks, never computed around.
    /// </summary>
    public static IReadOnlyList<VerificationIssue> Arithmetic(Invoice invoice, decimal tolerance)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);
        var issues = new List<VerificationIssue>();
        var lines = invoice.LineItems;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Quantity is { } quantity && line.UnitPrice is { } unit && line.LineTotal is { } total
                && SameCurrency(unit, total))
                Compare(issues, $"line_items[{i}].line_total", total, quantity * unit.Amount,
                    $"quantity {quantity} x unit price {unit.Amount}", tolerance);
        }

        var lineTotals = lines.Select(l => l.LineTotal).ToList();
        var allLineTotals = lines.Count > 0 && lineTotals.All(t => t is not null);

        if (invoice.Subtotal is { } subtotal && allLineTotals && lineTotals.All(t => SameCurrency(t!, subtotal)))
            Compare(issues, "subtotal", subtotal, lineTotals.Sum(t => t!.Amount), "the sum of the line totals", tolerance);

        // Each line's VAT may be rounded separately on the document, so allow the tolerance once per line.
        if (invoice.TaxTotal is { } tax && allLineTotals
            && lines.All(l => l.TaxRatePercent is not null && SameCurrency(l.LineTotal!, tax)))
            Compare(issues, "tax_total", tax, lines.Sum(l => l.LineTotal!.Amount * l.TaxRatePercent!.Value / 100m),
                "the VAT on the line totals", tolerance * lines.Count);

        if (invoice.Subtotal is { } net && invoice.TaxTotal is { } vat && invoice.Total is { } gross
            && SameCurrency(net, vat) && SameCurrency(net, gross))
            Compare(issues, "total", gross, net.Amount + vat.Amount, "subtotal + tax total", tolerance);

        return issues;
    }

    /// <summary>
    /// Makes sure the arithmetic can actually reconcile the total, so a wrong total can never be approved because a
    /// check was skipped: at least one line item, a line total and a VAT rate (0 to 100 %) on every line, a subtotal
    /// and a tax total (0 when no VAT is due). Each missing piece is an Error, as is a total of zero or less (a credit
    /// note or an empty invoice is never auto-approved). <see cref="Arithmetic"/> then compares the amounts.
    /// </summary>
    public static IReadOnlyList<VerificationIssue> ArithmeticCoverage(Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var issues = new List<VerificationIssue>();
        void Error(string field, string message) => issues.Add(new(field, message, IssueSeverity.Error));

        var lines = invoice.LineItems;
        if (lines.Count == 0)
            Error("line_items", "The invoice has no line items, so its subtotal can't be checked.");

        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].LineTotal is null)
                Error($"line_items[{i}].line_total", "The line total is missing, so the subtotal can't be checked.");
            if (lines[i].TaxRatePercent is not { } rate)
                Error($"line_items[{i}].tax_rate_percent", "The VAT rate is missing, so the tax total can't be checked.");
            else if (rate is < 0m or > 100m)
                Error($"line_items[{i}].tax_rate_percent", $"The VAT rate {rate}% is not between 0 and 100.");
        }

        if (invoice.Subtotal is null)
            Error("subtotal", "The subtotal is missing, so the total can't be checked against the line items.");
        if (invoice.TaxTotal is null)
            Error("tax_total", "The tax total is missing, so the total can't be checked.");
        if (invoice.Total is { Amount: <= 0m } total)
            Error("total", $"The total {total} is not a positive amount.");

        return issues;
    }

    private static bool SameCurrency(Money a, Money b) =>
        string.Equals(a.Currency, b.Currency, StringComparison.OrdinalIgnoreCase);

    private static void Compare(
        List<VerificationIssue> issues, string field, Money printed, decimal computed, string basis, decimal tolerance)
    {
        if (Math.Abs(printed.Amount - computed) > tolerance)
            issues.Add(new(field,
                $"Printed {printed} but {basis} gives {computed} {printed.Currency}.",
                IssueSeverity.Error));
    }
}
