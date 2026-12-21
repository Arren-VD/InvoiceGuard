using System.Globalization;
using InvoiceGuard.Core.Contracts;
using InvoiceGuard.Core.Domain;
using InvoiceGuard.Core.Pipeline;

namespace InvoiceGuard.Evals.Scoring;

/// <summary>The labelled answer for one eval invoice: what extraction should return and what the policy should decide.</summary>
/// <param name="File">The invoice file name, next to the expectation file.</param>
/// <param name="ReasonCodes">The reason codes expected, compared as a set. Empty for an auto-approval.</param>
/// <param name="ContractCitations">The sections a correct contract check cites for its violations; null when none.</param>
public sealed record EvalExpectation(
    string File,
    DecisionOutcome Decision,
    IReadOnlyList<ReasonCode> ReasonCodes,
    Invoice Invoice,
    IReadOnlyList<CitedSection>? ContractCitations = null);

/// <summary>One compared field. Values are formatted for a report, with invariant culture.</summary>
public sealed record FieldCheck(string Field, bool Correct, string? Expected, string? Actual);

/// <summary>How one eval invoice scored.</summary>
public sealed record EvalCaseScore(
    string File,
    IReadOnlyList<FieldCheck> Fields,
    DecisionOutcome ExpectedDecision,
    DecisionOutcome ActualDecision,
    IReadOnlyList<ReasonCode> ExpectedReasons,
    IReadOnlyList<ReasonCode> ActualReasons,
    decimal CostUsd,
    ContractScore? Contract = null)
{
    public int FieldsCorrect => Fields.Count(f => f.Correct);

    public bool DecisionCorrect => ExpectedDecision == ActualDecision;

    /// <summary>True when the outcome is right and the reason codes match the expected set exactly.</summary>
    public bool ReasonsCorrect => DecisionCorrect && ExpectedReasons.ToHashSet().SetEquals(ActualReasons);
}

/// <summary>
/// How the contract-terms check did on one invoice; null when it didn't run.
/// </summary>
/// <param name="Findings">Every finding the check reported, complying or not.</param>
/// <param name="GroundedFindings">
/// Findings whose cited clause was among the clauses the check was given and whose quote is in that clause: checked
/// here again, independently of the parser that should already enforce it (faithfulness).
/// </param>
/// <param name="CitingExpected">Violations that cite one of the expected sections (citation accuracy).</param>
/// <param name="ExpectedRetrieved">
/// Whether any expected section was among the clauses the check read (context recall); null without expected citations.
/// </param>
public sealed record ContractScore(int Findings, int GroundedFindings, int Violations, int CitingExpected,
    bool? ExpectedRetrieved);

/// <summary>The contract check's scores summed over a run.</summary>
/// <param name="Faithfulness">Grounded findings as a share of all findings; null when there were none.</param>
/// <param name="CitationAccuracy">Violations citing an expected section, over violations in labelled cases; null for none.</param>
/// <param name="ContextRecall">Labelled cases whose expected section was retrieved, over labelled cases; null for none.</param>
public sealed record ContractSummary(int Checks, int Findings, double? Faithfulness, double? CitationAccuracy,
    double? ContextRecall)
{
    public static ContractSummary From(IReadOnlyCollection<EvalCaseScore> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        var checks = scores.Select(s => s.Contract).OfType<ContractScore>().ToList();
        var labelled = checks.Where(c => c.ExpectedRetrieved is not null).ToList();
        var findings = checks.Sum(c => c.Findings);
        var violations = labelled.Sum(c => c.Violations);
        return new(checks.Count, findings,
            findings == 0 ? null : (double)checks.Sum(c => c.GroundedFindings) / findings,
            violations == 0 ? null : (double)labelled.Sum(c => c.CitingExpected) / violations,
            labelled.Count == 0 ? null : (double)labelled.Count(c => c.ExpectedRetrieved == true) / labelled.Count);
    }
}

/// <summary>Totals over an eval run.</summary>
public sealed record EvalSummary(
    int Cases,
    int FieldsCorrect,
    int FieldsTotal,
    int DecisionsCorrect,
    int ReasonsCorrect,
    decimal CostUsd)
{
    /// <summary>Correct fields as a share of all fields, 0 when there are none.</summary>
    public decimal FieldAccuracy => FieldsTotal == 0 ? 0m : (decimal)FieldsCorrect / FieldsTotal;

    public static EvalSummary From(IReadOnlyCollection<EvalCaseScore> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        return new(
            scores.Count,
            scores.Sum(s => s.FieldsCorrect),
            scores.Sum(s => s.Fields.Count),
            scores.Count(s => s.DecisionCorrect),
            scores.Count(s => s.ReasonsCorrect),
            scores.Sum(s => s.CostUsd));
    }
}

/// <summary>
/// Compares a pipeline result with its labelled expectation, field by field. Pure: no I/O, no model.
/// Text is compared ignoring case and repeated whitespace, VAT ids ignoring spacing and punctuation, amounts exactly.
/// A field expected to be null is correct only when the extraction also left it null, so a guess counts as wrong.
/// </summary>
public static class EvalScorer
{
    private const int FieldsPerLine = 5;

    public static EvalCaseScore Score(EvalExpectation expected, PipelineResult actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        return new(
            expected.File,
            CompareInvoices(expected.Invoice, actual.Extraction.Invoice),
            expected.Decision,
            actual.Decision.Outcome,
            expected.ReasonCodes,
            [.. actual.Decision.Reasons.Select(r => r.Code).Distinct()],
            actual.CostUsd,
            actual.ContractCheck is { } check ? ScoreContract(check, expected.ContractCitations) : null);
    }

    /// <summary>Faithfulness and citation scores for one contract check. Pure, like the rest of the scorer.</summary>
    public static ContractScore ScoreContract(ContractCheckOutcome check, IReadOnlyList<CitedSection>? expected)
    {
        ArgumentNullException.ThrowIfNull(check);
        var clauses = check.Clauses.ToDictionary(c => c.ClauseId, StringComparer.Ordinal);
        var grounded = check.Findings.Count(f => clauses.TryGetValue(f.ClauseId, out var clause)
            && NormaliseText(f.Quote) is { } quote
            && (NormaliseText(clause.Text) ?? "").Contains(quote, StringComparison.OrdinalIgnoreCase));
        var violations = check.Violations;
        var citingExpected = expected is null ? 0 : violations.Count(v =>
            clauses.TryGetValue(v.ClauseId, out var clause) && expected.Any(e => e.Matches(clause)));
        bool? retrieved = expected is null ? null : check.Clauses.Any(c => expected.Any(e => e.Matches(c)));
        return new ContractScore(check.Findings.Count, grounded, violations.Count, citingExpected, retrieved);
    }

    /// <summary>Compares every header field and every line item field. A null <paramref name="actual"/> gets every field wrong.</summary>
    public static IReadOnlyList<FieldCheck> CompareInvoices(Invoice expected, Invoice? actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var checks = new List<FieldCheck>
        {
            Text("invoiceNumber", expected.InvoiceNumber, actual?.InvoiceNumber, actual is null),
            Date("invoiceDate", expected.InvoiceDate, actual?.InvoiceDate, actual is null),
            Date("dueDate", expected.DueDate, actual?.DueDate, actual is null),
            Text("vendorName", expected.VendorName, actual?.VendorName, actual is null),
            Vat("vendorVatId", expected.VendorVatId, actual?.VendorVatId, actual is null),
            Text("poNumber", expected.PoNumber, actual?.PoNumber, actual is null),
            Text("currency", expected.Currency, actual?.Currency, actual is null),
            MoneyField("subtotal", expected.Subtotal, actual?.Subtotal, actual is null),
            MoneyField("taxTotal", expected.TaxTotal, actual?.TaxTotal, actual is null),
            MoneyField("total", expected.Total, actual?.Total, actual is null),
        };

        var actualLines = actual?.LineItems ?? [];
        var lineCount = Math.Max(expected.LineItems.Count, actualLines.Count);
        for (var i = 0; i < lineCount; i++)
        {
            var e = i < expected.LineItems.Count ? expected.LineItems[i] : null;
            var a = i < actualLines.Count ? actualLines[i] : null;
            if (e is null)
            {
                checks.Add(new($"lineItems[{i}]", false, "(no line)", "unexpected line"));
                // An extra line costs as many fields as a missing one.
                for (var k = 1; k < FieldsPerLine; k++)
                    checks.Add(new($"lineItems[{i}]", false, null, null));
                continue;
            }

            var missing = a is null;
            var prefix = $"lineItems[{i}].";
            checks.Add(Text(prefix + "description", e.Description, a?.Description, missing));
            checks.Add(Number(prefix + "quantity", e.Quantity, a?.Quantity, missing));
            checks.Add(MoneyField(prefix + "unitPrice", e.UnitPrice, a?.UnitPrice, missing));
            checks.Add(Number(prefix + "taxRatePercent", e.TaxRatePercent, a?.TaxRatePercent, missing));
            checks.Add(MoneyField(prefix + "lineTotal", e.LineTotal, a?.LineTotal, missing));
        }
        return checks;
    }

    private const string Missing = "(not extracted)";

    private static FieldCheck Text(string field, string? expected, string? actual, bool missing) =>
        new(field, !missing && string.Equals(NormaliseText(expected), NormaliseText(actual), StringComparison.OrdinalIgnoreCase),
            expected, missing ? Missing : actual);

    private static FieldCheck Vat(string field, string? expected, string? actual, bool missing) =>
        new(field, !missing && string.Equals(VatIds.Key(expected), VatIds.Key(actual), StringComparison.Ordinal),
            expected, missing ? Missing : actual);

    private static FieldCheck Date(string field, DateOnly? expected, DateOnly? actual, bool missing) =>
        new(field, !missing && expected == actual, Format(expected), missing ? Missing : Format(actual));

    private static FieldCheck Number(string field, decimal? expected, decimal? actual, bool missing) =>
        new(field, !missing && expected == actual, Format(expected), missing ? Missing : Format(actual));

    private static FieldCheck MoneyField(string field, Money? expected, Money? actual, bool missing)
    {
        var equal = (expected, actual) switch
        {
            (null, null) => true,
            ({ } e, { } a) => e.Amount == a.Amount && string.Equals(e.Currency, a.Currency, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
        return new(field, !missing && equal, Format(expected), missing ? Missing : Format(actual));
    }

    /// <summary>Trims and collapses runs of whitespace to one space; null and blank become null.</summary>
    public static string? NormaliseText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string? Format(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Format(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string? Format(Money? value) =>
        value is null ? null : string.Create(CultureInfo.InvariantCulture, $"{value.Currency} {value.Amount}");
}
