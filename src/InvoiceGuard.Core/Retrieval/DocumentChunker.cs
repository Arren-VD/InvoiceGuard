using System.Text;
using System.Text.RegularExpressions;

namespace InvoiceGuard.Core.Retrieval;

/// <summary>
/// Splits a <see cref="KnowledgeDocument"/> into <see cref="Clause"/>s along its structure, so a search returns the
/// one clause that matters instead of a whole contract. Each <c>## heading</c> starts a section. A section that fits in
/// <c>maxChars</c> is one clause; a longer one is packed paragraph by paragraph, a paragraph that is too long on its
/// own is split at sentence ends, and a sentence that is too long is cut. Text before the first <c>##</c> heading,
/// other than <c># title</c> lines, is the "Introduction" section. Deterministic: the same document always gives the
/// same clause ids, which the retrieval evals rely on.
/// </summary>
public static partial class DocumentChunker
{
    public const string IntroductionSection = "Introduction";

    /// <summary>Bumped whenever the splitting rules change, so ingestion re-indexes documents chunked the old way.</summary>
    public const int Version = 1;

    private const int MaxSlugLength = 40;

    public static IReadOnlyList<Clause> Split(KnowledgeDocument document, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChars, 1);

        var clauses = new List<Clause>();
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (heading, body) in Sections(document.Text))
        {
            var parts = Pack(Paragraphs(body), maxChars);
            var baseId = $"{document.DocumentId}#{Slug(heading)}";
            for (var i = 0; i < parts.Count; i++)
            {
                var id = Unique(i == 0 ? baseId : $"{baseId}-{i + 1}", usedIds);
                clauses.Add(new Clause(id, document.DocumentId, document.Title, document.Kind, document.VendorId,
                    document.EffectiveFrom, document.EffectiveTo, heading, parts[i]));
            }
        }
        return clauses;
    }

    private static IEnumerable<(string Heading, string Body)> Sections(string text)
    {
        var heading = IntroductionSection;
        var body = new StringBuilder();
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (body.ToString().Trim().Length > 0)
                    yield return (heading, body.ToString());
                heading = line[3..].Trim();
                body.Clear();
            }
            else if (!line.StartsWith("# ", StringComparison.Ordinal))
            {
                body.Append(line).Append('\n');
            }
        }
        if (body.ToString().Trim().Length > 0)
            yield return (heading, body.ToString());
    }

    /// <summary>Paragraphs with their inner line breaks folded into spaces, so a clause reads as running text.</summary>
    private static IEnumerable<string> Paragraphs(string body) =>
        BlankLines().Split(body)
            .Select(p => Whitespace().Replace(p, " ").Trim())
            .Where(p => p.Length > 0);

    private static List<string> Pack(IEnumerable<string> paragraphs, int maxChars)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        foreach (var piece in paragraphs.SelectMany(p => p.Length <= maxChars ? [p] : Sentences(p, maxChars)))
        {
            if (current.Length > 0 && current.Length + 1 + piece.Length > maxChars)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0)
                current.Append('\n');
            current.Append(piece);
        }
        if (current.Length > 0)
            parts.Add(current.ToString());
        return parts;
    }

    /// <summary>A paragraph that is too long, as pieces that each fit: whole sentences where possible.</summary>
    private static IEnumerable<string> Sentences(string paragraph, int maxChars)
    {
        foreach (var sentence in SentenceEnd().Split(paragraph))
        {
            for (var start = 0; start < sentence.Length; start += maxChars)
                yield return sentence.Substring(start, Math.Min(maxChars, sentence.Length - start)).Trim();
        }
    }

    internal static string Slug(string heading)
    {
        var slug = NonAlphanumeric().Replace(heading.ToLowerInvariant(), "-").Trim('-');
        if (slug.Length > MaxSlugLength)
            slug = slug[..MaxSlugLength].TrimEnd('-');
        return slug.Length == 0 ? "section" : slug;
    }

    private static string Unique(string id, HashSet<string> used)
    {
        var candidate = id;
        for (var n = 2; !used.Add(candidate); n++)
            candidate = $"{id}~{n}";
        return candidate;
    }

    [GeneratedRegex(@"\n[ \t]*\n", RegexOptions.CultureInvariant)]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"(?<=[.!?;])\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceEnd();

    [GeneratedRegex("[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonAlphanumeric();
}
