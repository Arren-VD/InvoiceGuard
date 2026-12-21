namespace InvoiceGuard.Core.AI;

/// <summary>
/// The seam between InvoiceGuard and an embedding API, for retrieval over contracts and policies. The implementation
/// lives in <c>InvoiceGuard.Infrastructure</c> (Gemini), picked by config <c>Retrieval:EmbeddingProvider</c>; unit
/// tests use a fake. Only <see cref="GuardedModelCaller"/> calls it (ARC-3), so every embedding call is limited,
/// costed and audited like any other model call.
/// </summary>
public interface IEmbeddingClient
{
    Task<EmbeddingResponse> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken = default);
}

/// <summary>What the vectors are for. Retrieval models embed a stored passage and a search query differently.</summary>
public enum EmbeddingPurpose
{
    /// <summary>A clause that goes into the index.</summary>
    Document,
    /// <summary>A search query that is compared with the index.</summary>
    Query,
}

/// <summary>One batch of texts to embed, all with the same model, purpose and vector size.</summary>
public sealed record EmbeddingRequest(string Model, IReadOnlyList<string> Texts, EmbeddingPurpose Purpose, int Dimensions);

/// <summary>
/// One vector per input text, in the same order. <see cref="InputTokens"/> is what the provider bills; a client whose
/// API doesn't report it estimates it, and says so in its own summary.
/// </summary>
public sealed record EmbeddingResponse(string Model, IReadOnlyList<float[]> Vectors, long InputTokens, long LatencyMs);
