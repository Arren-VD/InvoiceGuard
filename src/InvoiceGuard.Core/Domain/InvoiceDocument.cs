namespace InvoiceGuard.Core.Domain;

/// <summary>An invoice file as the model receives it: its name, its media type and its bytes.</summary>
public sealed record InvoiceDocument(string FileName, string MediaType, byte[] Content)
{
    private const string PdfMediaType = "application/pdf";

    private static readonly Dictionary<string, string> MediaTypesByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = PdfMediaType,
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
    };

    public bool IsPdf => string.Equals(MediaType, PdfMediaType, StringComparison.Ordinal);

    public static bool IsSupported(string path) => MediaTypesByExtension.ContainsKey(Path.GetExtension(path));

    /// <summary>
    /// Builds a document from uploaded bytes. The type comes from the content (magic bytes), never from the file
    /// name or a client-supplied content type (SEC-2). Returns null for anything that isn't a supported type.
    /// </summary>
    public static InvoiceDocument? FromUpload(string fileName, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var mediaType = DetectMediaType(content);
        if (mediaType is null) return null;
        var safeName = Path.GetFileName(fileName ?? "");
        return new InvoiceDocument(string.IsNullOrWhiteSpace(safeName) ? "upload" : safeName, mediaType, content);
    }

    /// <summary>Reads a local file. Its type comes from the extension; the caller chose the file.</summary>
    public static async Task<InvoiceDocument> FromFileAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!MediaTypesByExtension.TryGetValue(Path.GetExtension(path), out var mediaType))
            throw new NotSupportedException(
                $"'{Path.GetFileName(path)}' is not a supported invoice file. Use PDF, PNG, JPEG, WebP or GIF.");
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        return new InvoiceDocument(Path.GetFileName(path), mediaType, bytes);
    }

    /// <summary>The media type the content's leading bytes identify, or null if it isn't a supported type.</summary>
    internal static string? DetectMediaType(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith("%PDF-"u8)) return PdfMediaType;
        if (content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return "image/png";
        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return "image/jpeg";
        if (content.StartsWith("GIF87a"u8) || content.StartsWith("GIF89a"u8)) return "image/gif";
        if (content.Length >= 12 && content.StartsWith("RIFF"u8) && content[8..12].SequenceEqual("WEBP"u8))
            return "image/webp";
        return null;
    }
}
