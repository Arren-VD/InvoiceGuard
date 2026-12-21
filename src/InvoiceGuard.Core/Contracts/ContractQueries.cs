using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.Contracts;

/// <summary>
/// Turns an invoice into search queries for its contract terms, in plain code: one for the payment period, one for
/// surcharges and fees, and one per distinct line item for its agreed price. A query per term finds the clause for
/// that term even when a contract has dozens of others, which one query for the whole invoice would not.
/// Line descriptions come from the invoice, so they are cleaned and capped; they are only ever search text and
/// delimited prompt data, never instructions.
/// </summary>
public static class ContractQueries
{
    public const string PaymentTerms = "payment terms: how many days after the invoice date payment is due";
    public const string Surcharges = "surcharges, fees and extra charges that may or may not be invoiced";

    /// <summary>Line items searched for a price, at most; the rest share the clauses these find.</summary>
    public const int MaxLineQueries = 10;

    private const int MaxDescriptionLength = 120;

    public static IReadOnlyList<string> Build(Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var lines = invoice.LineItems
            .Select(l => Clean(l.Description))
            .Where(d => d.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxLineQueries)
            .Select(d => $"agreed unit price for {d}");
        return [PaymentTerms, Surcharges, .. lines];
    }

    /// <summary>The queries as one request text for the reranker.</summary>
    public static string Describe(IReadOnlyList<string> queries)
    {
        ArgumentNullException.ThrowIfNull(queries);
        return "The invoice's terms to check:\n" + string.Join('\n', queries.Select(q => $"- {q}"));
    }

    internal static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var words = new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var clean = string.Join(' ', words);
        return clean.Length <= MaxDescriptionLength ? clean : clean[..MaxDescriptionLength].TrimEnd();
    }
}
