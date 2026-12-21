using InvoiceGuard.Core.Retrieval;

namespace InvoiceGuard.Infrastructure;

/// <summary>
/// Loads the knowledge base from a folder: every <c>*.md</c> file directly in it is one contract or policy, in the
/// format <see cref="KnowledgeDocumentParser"/> reads. The folder is the whole knowledge base, so ingesting it also
/// removes documents whose file is gone.
/// </summary>
public static class KnowledgeFolder
{
    /// <summary>A contract or policy is text; anything larger is a mistake (a wrong file), not a document.</summary>
    public const long MaxFileBytes = 1024 * 1024;

    /// <summary>
    /// Reads and parses every document. Throws <see cref="DirectoryNotFoundException"/> for a missing folder, and
    /// <see cref="FormatException"/> naming the file for one that is too large or invalid, so nothing half-loaded
    /// is ingested.
    /// </summary>
    public static async Task<IReadOnlyList<KnowledgeDocument>> LoadAsync(string folder,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var root = Path.GetFullPath(folder);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"The knowledge folder '{root}' does not exist.");

        var documents = new List<KnowledgeDocument>();
        foreach (var path in Directory.EnumerateFiles(root, "*.md", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal))
        {
            var file = new FileInfo(path);
            // A link could point outside the folder; only plain files are read (SEC-3).
            if (file.LinkTarget is not null)
                throw new FormatException($"Knowledge document '{file.Name}' is a link; copy the file in instead.");
            if (file.Length > MaxFileBytes)
                throw new FormatException($"Knowledge document '{file.Name}' is larger than {MaxFileBytes} bytes.");
            var text = await File.ReadAllTextAsync(path, cancellationToken);
            documents.Add(KnowledgeDocumentParser.Parse(file.Name, text));
        }
        return documents;
    }
}
