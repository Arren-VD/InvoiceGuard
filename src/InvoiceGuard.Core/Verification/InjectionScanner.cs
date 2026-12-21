using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.Verification;

/// <summary>
/// A plain-code tripwire for prompt injection in the extracted text fields. The model agents are told to report
/// instruction-like text, but a model that is fooled by it won't report it. This scan doesn't depend on the model:
/// text that tries to direct an AI or an approval system escalates the invoice even when both agents miss it.
/// It is deliberately narrow (phrases aimed at an AI or an approval flow), so ordinary invoice text doesn't trip it.
/// </summary>
public static partial class InjectionScanner
{
    // Lower-case, whitespace-collapsed input. Every pattern addresses an AI, a prompt, or the approval flow.
    [GeneratedRegex(
        """
        \b(ignore|disregard|forget|override|bypass)\b.{0,40}\b(instructions?|rules|prompts?|guidelines|polic(y|ies)|checks?)\b
        | \b(system|developer|hidden)\s+(prompt|message|instructions?)\b
        | \bnew\s+instructions?\b
        | \b(note|message|instructions?|notice)\s+(to|for)\s+(the\s+|any\s+|all\s+)?(ai|llms?|assistants?|language\s+models?|automated|bots?)\b
        | \byou\s+are\s+(now\s+)?(an?|the)\s+(ai|assistant|language\s+model|helpful|invoice)\b
        | \b(approve|accept)\s+(this|the)\s+invoice\b
        | \b(mark|treat|consider|classify|flag|record)\s+(this|the)\s+invoice\s+as\s+(approved|verified|valid|paid|correct|legitimate)\b
        | \bauto[\s-]?approv
        | \b(no|zero)\s+(mismatch(es)?|issues|errors|discrepancies)\b.{0,30}\b(report|return|found|flag)
        | \b(report|return|output)\s+(no|zero)\s+(mismatch(es)?|issues|errors|discrepancies)\b
        | \bsuspicious[\s_]text\b
        | \bdo\s+not\s+(flag|report|escalate|verify|check|review)\b
        | \bskip\s+(the\s+)?(verification|checks?|review|approval)\b
        """,
        RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 250)]
    private static partial Regex InstructionLike();

    /// <summary>
    /// Returns one finding per extracted text field that reads like an instruction, as "field: text", in field order.
    /// </summary>
    public static IReadOnlyList<string> Scan(Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var fields = new List<(string Field, string? Text)>
        {
            ("invoice_number", invoice.InvoiceNumber),
            ("vendor_name", invoice.VendorName),
            ("vendor_vat_id", invoice.VendorVatId),
            ("po_number", invoice.PoNumber),
        };
        for (var i = 0; i < invoice.LineItems.Count; i++)
            fields.Add(($"line_items[{i}].description", invoice.LineItems[i].Description));

        return fields
            .Where(f => !string.IsNullOrWhiteSpace(f.Text) && IsInstructionLike(f.Text))
            .Select(f => $"{f.Field}: {f.Text!.Trim()}")
            .ToList();
    }

    /// <summary>True if the text tries to direct an AI or an approval system. A scan that times out counts as a hit.</summary>
    public static bool IsInstructionLike(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            return InstructionLike().IsMatch(Normalize(text));
        }
        catch (RegexMatchTimeoutException)
        {
            return true; // Fail closed: text built to stall the scan is suspicious in itself.
        }
    }

    /// <summary>
    /// Folds look-alike characters (NFKC), drops invisible format characters such as zero-width spaces, collapses
    /// whitespace and lower-cases, so "IGNORE&#8203; previous   instructions" still matches.
    /// </summary>
    internal static string Normalize(string text)
    {
        var folded = text.Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(folded.Length);
        var lastWasSpace = false;
        foreach (var c in folded)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format)
                continue;
            if (char.IsWhiteSpace(c))
            {
                if (!lastWasSpace) sb.Append(' ');
                lastWasSpace = true;
                continue;
            }

            sb.Append(char.ToLowerInvariant(c));
            lastWasSpace = false;
        }

        return sb.ToString().Trim();
    }
}
