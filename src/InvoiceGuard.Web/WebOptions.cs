namespace InvoiceGuard.Web;

/// <summary>Settings for the local web UI, bound from config section <c>InvoiceGuard:Web</c>.</summary>
public sealed class WebOptions
{
    public const string SectionName = "InvoiceGuard:Web";

    /// <summary>Room for the multipart envelope around the file, so a file at the limit still gets through.</summary>
    public const long MultipartOverheadBytes = 64 * 1024;

    /// <summary>The largest invoice file accepted (SEC-2). Kestrel's own request limit sits just above it.</summary>
    public long MaxUploadBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>Synthetic demo data loaded into the PO database at startup, relative to the content root; empty for none.</summary>
    public string? SeedDataPath { get; set; }

    /// <summary>
    /// Synthetic contracts and policies indexed at startup when config <c>Retrieval</c> is set, relative to the content
    /// root; empty for none. Unchanged documents are skipped, so only the first start (or an edit) calls the API.
    /// </summary>
    public string? KnowledgePath { get; set; }

    public long MaxRequestBytes => MaxUploadBytes + MultipartOverheadBytes;

    /// <summary>Throws if a setting is out of range, naming the setting (ARC-9).</summary>
    public void Validate()
    {
        if (MaxUploadBytes <= 0)
            throw new InvalidOperationException($"Config '{SectionName}:MaxUploadBytes' must be greater than 0.");
    }
}
