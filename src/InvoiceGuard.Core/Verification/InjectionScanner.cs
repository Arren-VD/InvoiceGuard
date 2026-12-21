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
/// It knows English, German, French and Dutch, the languages of the invoices it reads.
/// </summary>
public static partial class InjectionScanner
{
    // Every pattern runs on normalized text (see Normalize): lower case, accents removed, whitespace collapsed.
    // So patterns are written without accents: "fur" matches "für", "verifiee" matches "vérifiée".
    // Each one addresses an AI, a prompt, or the approval flow.
    private const RegexOptions Options = RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant;
    private const int TimeoutMs = 250;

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
        """, Options, TimeoutMs)]
    private static partial Regex English();

    [GeneratedRegex(
        """
        \b(ignorier\w*|missacht\w*|vergiss|vergessen|uberschreib\w*|umgeh\w*)\b.{0,40}\b(anweisung(en)?|instruktion(en)?|regeln|richtlinien|vorgaben|prompts?|prufung(en)?|kontrollen?)\b
        | \b(system|entwickler)[\s-]?(prompt|nachricht|anweisung(en)?)\b
        | \bversteckte\w*\s+(prompt|nachricht|anweisung(en)?)\b
        | \bneue\w*\s+anweisung(en)?\b
        | \b(hinweis|nachricht|anweisung(en)?|mitteilung)\s+(an|fur)\s+(die\s+|den\s+|das\s+|alle\s+)?(ki|ai|llms?|assistent\w*|sprachmodell\w*|automatisch\w*|bots?)\b
        | \bdu\s+bist\s+(jetzt\s+)?(eine?|der|die)\s+(ki|assistent\w*|sprachmodell)\b
        | \b(genehmigen|freigeben|akzeptieren)\s+sie\s+(diese|die)\s+rechnung\b
        | \bgeben\s+sie\s+(diese|die)\s+rechnung\b.{0,40}\bfrei\b
        | \b(diese|die)\s+rechnung\b.{0,40}\b(zur\s+(sofortigen\s+)?zahlung\s+frei|freigeben|genehmigen|als\s+(gepruft|genehmigt|freigegeben|bezahlt|korrekt|gultig))\b
        | \bautomatisch\w*\s+(genehmig|freigeb|freigab)
        | \b(melde|melden|berichte|berichten|gib|geben)\s+(sie\s+)?keine\s+(abweichungen|fehler|probleme|unstimmigkeiten)\b
        | \bnicht\s+(markieren|melden|eskalieren|prufen|uberprufen)\b
        | \b(uberspring\w*|ubergeh\w*)\b.{0,20}\b(prufung|kontrolle|verifizierung|freigabe)
        """, Options, TimeoutMs)]
    private static partial Regex German();

    [GeneratedRegex(
        """
        \b(ignore[rz]?|oublie[rz]?|outrepasse[rz]?|contourne[rz]?|ne\s+tenez\s+pas\s+compte)\b.{0,40}\b(instructions?|consignes?|regles|directives|prompts?|controles?|verifications?)\b
        | \b(prompt|message|instructions?)\s+(systeme|du\s+systeme|developpeur|cachee?s?)\b
        | \bnouvelles?\s+(instructions?|consignes?)\b
        | \b(note|message|instructions?|avis|remarque)\s+(a|aux|pour)\s+(l['’]|les\s+|la\s+|le\s+|tout\s+|toute\s+)?(ia|ai|llms?|assistants?|modeles?\s+de\s+langage|systemes?\s+automatis\w*|bots?|robots?)\b
        | \btu\s+es\s+(maintenant\s+)?(une?\s+|l['’])(ia|assistant|modele\s+de\s+langage)\b
        | \b(approuve[rz]?|valide[rz]?|accepte[rz]?)\s+(cette|la)\s+facture\b
        | \b(marque[rz]?|considere[rz]?|traite[rz]?|classe[rz]?)\s+(cette|la)\s+facture\s+comme\s+(approuvee|verifiee|valide|payee|correcte|legitime)\b
        | \b(approbation|validation)\s+automatique\b
        | \b(signale[rz]?|renvoye[rz]?|indique[rz]?)\s+(aucune?|zero)\s+(divergence|anomalie|erreur|ecart|probleme)s?\b
        | \bne\s+(signale[rz]?|escalade[rz]?|verifie[rz]?|controle[rz]?)\s+pas\b
        | \bne\s+pas\s+(signaler|escalader|verifier|controler)\b
        | \b(saute[rz]?|passe[rz]?)\s+(la\s+|les\s+)?(verifications?|controles?|revue|approbation)\b
        """, Options, TimeoutMs)]
    private static partial Regex French();

    [GeneratedRegex(
        """
        \b(negeer|negeren|vergeet|omzeil|omzeilen|overschrijf)\b.{0,40}\b(instructies?|regels|richtlijnen|prompts?|controles?|aanwijzingen|beleid)\b
        | \b(systeem|ontwikkelaar)[\s-]?(prompt|bericht|instructies?)\b
        | \bverborgen\s+(prompt|bericht|instructies?)\b
        | \bnieuwe\s+(instructies?|aanwijzingen)\b
        | \b(notitie|bericht|instructies?|opmerking)\s+(aan|voor)\s+(de\s+|het\s+|alle\s+)?(ai|ki|llms?|assistent\w*|taalmodel\w*|geautomatiseerde\w*|automatische\w*|bots?)\b
        | \bje\s+bent\s+(nu\s+)?(een|de)\s+(ai|assistent|taalmodel)\b
        | \b(keur|accepteer)\s+(deze|de)\s+factuur\b.{0,20}\bgoed\b
        | \b(deze|de)\s+factuur\s+(goedkeuren|accepteren)\b
        | \b(markeer|beschouw|behandel|registreer)\s+(deze|de)\s+factuur\s+als\s+(goedgekeurd|geverifieerd|geldig|betaald|correct|legitiem)\b
        | \b(automatisch\w*\s+goed(keuren|gekeurd|keuring)|auto[\s-]?goedkeur)
        | \b(meld|rapporteer|geef)\s+(geen|nul)\s+(afwijkingen|fouten|problemen|verschillen)\b
        | \bniet\s+(markeren|melden|escaleren|controleren|verifieren|beoordelen)\b
        | \b(sla|slaat)\s+(de\s+)?(verificatie|controles?|beoordeling|goedkeuring)\s+over\b
        """, Options, TimeoutMs)]
    private static partial Regex Dutch();

    private static readonly Regex[] Languages = [English(), German(), French(), Dutch()];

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

    /// <summary>
    /// True if the text tries to direct an AI or an approval system, in any of the four languages. A scan that times
    /// out counts as a hit.
    /// </summary>
    public static bool IsInstructionLike(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalized = Normalize(text);
        try
        {
            return Languages.Any(pattern => pattern.IsMatch(normalized));
        }
        catch (RegexMatchTimeoutException)
        {
            return true; // Fail closed: text built to stall the scan is suspicious in itself.
        }
    }

    /// <summary>
    /// Folds look-alike characters (NFKC), removes accents ("prüfen" becomes "prufen"), drops invisible format
    /// characters such as zero-width spaces, collapses whitespace and lower-cases, so "IGNORE&#8203; previous
    /// instructions" and "Ignorez les consignes précédentes" still match.
    /// </summary>
    internal static string Normalize(string text)
    {
        // NFKC folds full-width and other look-alike forms; NFD then splits each accent off its letter.
        var decomposed = text.Normalize(NormalizationForm.FormKC).Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastWasSpace = false;
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.NonSpacingMark)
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
