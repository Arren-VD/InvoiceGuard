namespace InvoiceGuard.Core.Verification;

/// <summary>
/// Plain-code checks on an extracted invoice. These run before the verifier's Claude pass. An Error issue
/// means the invoice can't be auto-approved.
/// </summary>
public static class DeterministicChecks
{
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
}
