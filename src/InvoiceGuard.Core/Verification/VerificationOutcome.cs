using System.Text;
using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.Verification;

public enum VerificationStatus
{
    /// <summary>Both the plain-code checks and the model pass ran. The issues say what they found.</summary>
    Completed,
    /// <summary>The invoice reached its cost cap before or during the model pass. Escalate it; don't retry.</summary>
    CostCapReached,
    /// <summary>A daily limit on model calls or spend is reached, or today's usage is unreadable. Escalate.</summary>
    DailyLimitReached,
    /// <summary>The model pass refused, was cut off, failed, or returned JSON that didn't parse. Escalate.</summary>
    Failed,
}

/// <summary>A difference the model pass found between the extracted JSON and the document.</summary>
public sealed record ExtractionMismatch(string Field, string? ExtractedValue, string? DocumentValue, string Explanation);

/// <summary>
/// What the verifier found. <see cref="Result"/> always holds the plain-code issues, plus one Error issue per
/// mismatch and, if the model pass did not complete, an Error issue saying so. Nothing here approves an invoice.
/// </summary>
/// <param name="Mismatches">The model pass's findings; non-empty means the pipeline may re-extract once.</param>
/// <param name="SuspiciousText">Instruction-like text the model pass found in the document. Never acted on.</param>
public sealed record VerificationOutcome(
    VerificationStatus Status,
    VerificationResult Result,
    IReadOnlyList<ExtractionMismatch> Mismatches,
    IReadOnlyList<string> SuspiciousText,
    string? Error)
{
    public bool NeedsReExtraction => Status == VerificationStatus.Completed && Mismatches.Count > 0;

    /// <summary>The findings as text for the extractor's correction hint.</summary>
    public string BuildCorrectionHint()
    {
        var hint = new StringBuilder();
        foreach (var m in Mismatches)
            hint.AppendLine($"- {m.Field}: extracted {m.ExtractedValue ?? "null"}, document shows " +
                            $"{m.DocumentValue ?? "nothing"}. {m.Explanation}");
        return hint.ToString().TrimEnd();
    }
}
