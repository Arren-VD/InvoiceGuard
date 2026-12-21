using System.Globalization;
using System.Text.RegularExpressions;

namespace InvoiceGuard.Core.Retrieval;

/// <summary>
/// Reads a knowledge document: a front-matter block of <c>key: value</c> lines between two <c>---</c> lines, then the
/// Markdown body. Keys: <c>id</c>, <c>title</c>, <c>kind</c> (contract or policy), <c>vendor</c> (required for a
/// contract, not allowed for a policy), <c>effective_from</c> and <c>effective_to</c> (YYYY-MM-DD, optional).
/// The host reads the file; this class only parses text, so Core stays free of file I/O.
/// </summary>
public static partial class KnowledgeDocumentParser
{
    private static readonly HashSet<string> KnownKeys =
        new(["id", "title", "kind", "vendor", "effective_from", "effective_to"], StringComparer.Ordinal);

    /// <summary>Parses one document. Throws <see cref="FormatException"/> naming <paramref name="sourceName"/> and the problem.</summary>
    public static KnowledgeDocument Parse(string sourceName, string text)
    {
        ArgumentNullException.ThrowIfNull(sourceName);
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        if (lines.Length == 0 || lines[0].Trim() != "---")
            throw Error(sourceName, "it must start with a '---' front-matter line.");
        var end = Array.FindIndex(lines, 1, l => l.Trim() == "---");
        if (end < 0)
            throw Error(sourceName, "the front matter has no closing '---' line.");

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in lines[1..end].Where(l => l.Trim().Length > 0))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            var key = colon < 0 ? line.Trim() : line[..colon].Trim();
            if (colon < 0 || !KnownKeys.Contains(key))
                throw Error(sourceName, $"unknown front-matter line '{line.Trim()}'.");
            if (!fields.TryAdd(key, line[(colon + 1)..].Trim()))
                throw Error(sourceName, $"'{key}' is set twice.");
        }

        var id = Required(sourceName, fields, "id");
        if (!DocumentIdPattern().IsMatch(id))
            throw Error(sourceName, $"id '{id}' must be lower-case letters, digits and dashes.");
        var kind = Required(sourceName, fields, "kind") switch
        {
            "contract" => KnowledgeKind.Contract,
            "policy" => KnowledgeKind.Policy,
            var other => throw Error(sourceName, $"kind '{other}' must be 'contract' or 'policy'."),
        };
        var vendor = fields.GetValueOrDefault("vendor") is { Length: > 0 } v ? v : null;
        if (kind == KnowledgeKind.Contract && vendor is null)
            throw Error(sourceName, "a contract needs a 'vendor'.");
        if (kind == KnowledgeKind.Policy && vendor is not null)
            throw Error(sourceName, "a policy applies to every vendor, so it can't have a 'vendor'.");

        var from = Date(sourceName, fields, "effective_from");
        var to = Date(sourceName, fields, "effective_to");
        if (from > to)
            throw Error(sourceName, "effective_from is after effective_to.");
        var body = string.Join('\n', lines[(end + 1)..]).Trim();
        if (body.Length == 0)
            throw Error(sourceName, "it has no text after the front matter.");

        return new KnowledgeDocument(id, Required(sourceName, fields, "title"), kind, vendor, from, to, body);
    }

    private static string Required(string sourceName, Dictionary<string, string> fields, string key) =>
        fields.GetValueOrDefault(key) is { Length: > 0 } value ? value : throw Error(sourceName, $"'{key}' is required.");

    private static DateOnly? Date(string sourceName, Dictionary<string, string> fields, string key)
    {
        if (fields.GetValueOrDefault(key) is not { Length: > 0 } value)
            return null;
        return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : throw Error(sourceName, $"{key} '{value}' must be a date as YYYY-MM-DD.");
    }

    private static FormatException Error(string sourceName, string problem) =>
        new($"Knowledge document '{sourceName}' is invalid: {problem}");

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex DocumentIdPattern();
}
