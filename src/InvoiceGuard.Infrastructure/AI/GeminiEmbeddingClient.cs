using System.Diagnostics;
using Google.GenAI;
using Google.GenAI.Types;
using InvoiceGuard.Core.AI;

namespace InvoiceGuard.Infrastructure.AI;

/// <summary>
/// Embeds texts with a Gemini embedding model through Google's official .NET SDK (<c>Google.GenAI</c>), all texts of a
/// request in one batch call. The SDK reads the key from <c>GEMINI_API_KEY</c>; this class never reads, stores or logs
/// a key. Retries and errors work as in <see cref="GeminiModelClient"/>.
/// </summary>
/// <remarks>
/// The Gemini API does not report token counts for embeddings (only Vertex AI does), so <see cref="EmbeddingResponse.InputTokens"/>
/// is estimated at four characters per token, rounded up. The cost in the audit log is an estimate either way.
/// </remarks>
internal sealed class GeminiEmbeddingClient(Client client) : IEmbeddingClient
{
    private const int CharsPerToken = 4;

    /// <summary>The default client. <paramref name="requestTimeout"/> bounds each HTTP attempt.</summary>
    public GeminiEmbeddingClient(TimeSpan requestTimeout)
        : this(new Client(httpOptions: new HttpOptions
        {
            RetryOptions = GeminiModelClient.RetryOptions,
            Timeout = checked((int)requestTimeout.TotalMilliseconds),
        }))
    {
    }

    public async Task<EmbeddingResponse> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stopwatch = Stopwatch.StartNew();
        EmbedContentResponse response;
        try
        {
            response = await client.Models.EmbedContentAsync(
                request.Model, BuildContents(request), BuildConfig(request), cancellationToken);
        }
        catch (ApiException ex)
        {
            throw GeminiModelClient.ToModelApiException(ex.StatusCode, ex.Status, ex.Message, ex);
        }
        stopwatch.Stop();

        var vectors = (response.Embeddings ?? [])
            .Select(e => e.Values is { } values ? values.Select(v => (float)v).ToArray() : [])
            .ToList();
        return new EmbeddingResponse(request.Model, vectors, EstimateTokens(request.Texts), stopwatch.ElapsedMilliseconds);
    }

    internal static List<Content> BuildContents(EmbeddingRequest request) =>
        [.. request.Texts.Select(text => new Content { Parts = [new Part { Text = text }] })];

    internal static EmbedContentConfig BuildConfig(EmbeddingRequest request) => new()
    {
        TaskType = request.Purpose switch
        {
            EmbeddingPurpose.Document => "RETRIEVAL_DOCUMENT",
            EmbeddingPurpose.Query => "RETRIEVAL_QUERY",
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Purpose, "Unknown embedding purpose."),
        },
        OutputDimensionality = request.Dimensions,
    };

    internal static long EstimateTokens(IReadOnlyList<string> texts) =>
        texts.Sum(t => ((long)t.Length + CharsPerToken - 1) / CharsPerToken);
}
