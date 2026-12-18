using System.Text.Json;

namespace InvoiceGuard.Core.AI;

/// <summary>
/// The one seam between InvoiceGuard and a model API. The implementations are <see cref="AnthropicModelClient"/> and
/// <see cref="GeminiModelClient"/>, picked by config <c>Provider</c>;
/// unit tests use a fake, so they never call the API.
/// </summary>
public interface IModelClient
{
    Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken = default);
}

/// <summary>One structured-output call: documents plus an instruction in, JSON matching <see cref="OutputSchema"/> out.</summary>
public sealed record ModelRequest(
    string Model,
    string SystemPrompt,
    IReadOnlyList<InvoiceDocument> Documents,
    string UserText,
    JsonElement OutputSchema,
    int MaxTokens,
    string Effort);

/// <param name="Model">The model that actually served the call (can differ from the requested one after a fallback).</param>
public sealed record ModelResponse(
    string Model,
    string? Text,
    string StopReason,
    TokenUsage Usage,
    long LatencyMs);

public sealed record TokenUsage(long InputTokens, long OutputTokens, long CacheCreationInputTokens, long CacheReadInputTokens);

/// <summary>An invoice file as the model receives it.</summary>
public sealed record InvoiceDocument(string FileName, string MediaType, byte[] Content)
{
    private static readonly Dictionary<string, string> MediaTypesByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
    };

    public bool IsPdf => MediaType == "application/pdf";

    public static bool IsSupported(string path) => MediaTypesByExtension.ContainsKey(Path.GetExtension(path));

    public static async Task<InvoiceDocument> FromFileAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!MediaTypesByExtension.TryGetValue(Path.GetExtension(path), out var mediaType))
            throw new NotSupportedException(
                $"'{Path.GetFileName(path)}' is not a supported invoice file. Use PDF, PNG, JPEG, WebP or GIF.");
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        return new InvoiceDocument(Path.GetFileName(path), mediaType, bytes);
    }
}
