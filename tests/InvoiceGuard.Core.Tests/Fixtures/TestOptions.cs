using InvoiceGuard.Core.Configuration;

namespace InvoiceGuard.Core.Tests.Fixtures;

public static class TestOptions
{
    public const string Model = "test-model";
    public const string EmbeddingModel = "test-embed";
    public const int EmbeddingDimensions = 4;

    /// <summary>Valid options with a valid Retrieval section; the embedding model is priced at 0.15 USD per million input tokens.</summary>
    public static InvoiceGuardOptions ValidWithRetrieval(decimal cap = 1m, bool rerank = true)
    {
        var options = Valid(cap);
        options.Pricing[EmbeddingModel] = new ModelPricing { InputPerMTok = 0.15m };
        options.Retrieval = Retrieval(rerank);
        return options;
    }

    public static RetrievalSettings Retrieval(bool rerank = true) => new()
    {
        EmbeddingProvider = "gemini",
        EmbeddingModel = EmbeddingModel,
        EmbeddingDimensions = EmbeddingDimensions,
        EmbeddingBatchSize = 2,
        MaxClauseChars = 1000,
        KeywordCandidates = 5,
        VectorCandidates = 5,
        FusedCandidates = 6,
        ClausesForCheck = 3,
        Rerank = rerank,
        Reranker = new ModelCallSettings { MaxTokens = 1024, Effort = "low" },
        ContractChecker = new ModelCallSettings { MaxTokens = 2048, Effort = "medium" },
    };

    public static InvoiceGuardOptions Valid(decimal cap = 1m) => new()
    {
        Provider = "anthropic",
        Model = Model,
        MaxCostPerInvoiceUsd = cap,
        MaxDailyCostUsd = 1000m,
        MaxDailyModelCalls = 1000,
        RequestTimeoutSeconds = 60,
        MaxSecondsPerInvoice = 300,
        Extractor = new ModelCallSettings { MaxTokens = 4096, Effort = "medium" },
        Verifier = new ModelCallSettings { MaxTokens = 4096, Effort = "medium" },
        AmountTolerance = 0.01m,
        Pricing = new Dictionary<string, ModelPricing>(StringComparer.OrdinalIgnoreCase)
        {
            [Model] = new ModelPricing { InputPerMTok = 3m, OutputPerMTok = 15m, CacheWritePerMTok = 3.75m, CacheReadPerMTok = 0.3m },
            ["big-model"] = new ModelPricing { InputPerMTok = 5m, OutputPerMTok = 25m, CacheWritePerMTok = 6.25m, CacheReadPerMTok = 0.5m },
        },
    };
}
