namespace InvoiceGuard.Core.Configuration;

/// <summary>
/// Settings for retrieval over contracts and purchasing policies, and for the contract-terms check built on it
/// (config <c>Retrieval</c>). Leave the section out to run without them.
/// </summary>
public sealed class RetrievalSettings
{
    public const string GeminiEmbeddingProvider = "gemini";

    /// <summary>Anthropic has no embedding API, so Gemini embeds even when Claude answers.</summary>
    public static readonly IReadOnlySet<string> AllowedEmbeddingProviders =
        new HashSet<string>([GeminiEmbeddingProvider], StringComparer.Ordinal);

    /// <summary>The API's limit on texts in one embedding request.</summary>
    public const int MaxEmbeddingBatchSize = 100;

    public string EmbeddingProvider { get; set; } = "";

    /// <summary>Embedding model id. Needs its own <c>Pricing</c> entry (input tokens only).</summary>
    public string EmbeddingModel { get; set; } = "";

    /// <summary>Vector size. Changing it re-embeds every document on the next ingestion.</summary>
    public int EmbeddingDimensions { get; set; }

    /// <summary>Texts per embedding request during ingestion, at most <see cref="MaxEmbeddingBatchSize"/>.</summary>
    public int EmbeddingBatchSize { get; set; }

    /// <summary>The longest clause, in characters. A longer section is split at paragraph or sentence ends.</summary>
    public int MaxClauseChars { get; set; }

    /// <summary>Best keyword (BM25) matches kept per query before fusion.</summary>
    public int KeywordCandidates { get; set; }

    /// <summary>Best vector (cosine) matches kept per query before fusion.</summary>
    public int VectorCandidates { get; set; }

    /// <summary>Clauses kept after reciprocal rank fusion of all keyword and vector lists; the reranker sees these.</summary>
    public int FusedCandidates { get; set; }

    /// <summary>Clauses the contract-terms check reads, after reranking.</summary>
    public int ClausesForCheck { get; set; }

    /// <summary>Whether a model reranks the fused candidates. Off saves one call per invoice.</summary>
    public bool Rerank { get; set; }

    public ModelCallSettings Reranker { get; set; } = new();

    public ModelCallSettings ContractChecker { get; set; } = new();

    internal void Validate(IReadOnlyDictionary<string, ModelPricing> pricing)
    {
        const string Section = "Retrieval";
        if (!AllowedEmbeddingProviders.Contains(EmbeddingProvider))
            throw new InvalidOperationException(
                $"Config '{Section}:EmbeddingProvider' must be one of: {string.Join(", ", AllowedEmbeddingProviders)}.");
        if (string.IsNullOrWhiteSpace(EmbeddingModel))
            throw new InvalidOperationException($"Config '{Section}:EmbeddingModel' is required.");
        if (!pricing.ContainsKey(EmbeddingModel))
            throw new InvalidOperationException($"Config 'Pricing' has no entry for embedding model '{EmbeddingModel}'.");
        Positive(EmbeddingDimensions, nameof(EmbeddingDimensions));
        if (EmbeddingBatchSize is <= 0 or > MaxEmbeddingBatchSize)
            throw new InvalidOperationException(
                $"Config '{Section}:{nameof(EmbeddingBatchSize)}' must be from 1 to {MaxEmbeddingBatchSize}.");
        if (MaxClauseChars < 200)
            throw new InvalidOperationException($"Config '{Section}:{nameof(MaxClauseChars)}' must be at least 200.");
        Positive(KeywordCandidates, nameof(KeywordCandidates));
        Positive(VectorCandidates, nameof(VectorCandidates));
        Positive(ClausesForCheck, nameof(ClausesForCheck));
        if (FusedCandidates < ClausesForCheck)
            throw new InvalidOperationException(
                $"Config '{Section}:{nameof(FusedCandidates)}' must be at least '{nameof(ClausesForCheck)}'.");
        if (Rerank)
            Reranker.Validate($"{Section}:{nameof(Reranker)}");
        ContractChecker.Validate($"{Section}:{nameof(ContractChecker)}");

        static void Positive(int value, string name)
        {
            if (value <= 0)
                throw new InvalidOperationException($"Config '{Section}:{name}' must be greater than 0.");
        }
    }
}
