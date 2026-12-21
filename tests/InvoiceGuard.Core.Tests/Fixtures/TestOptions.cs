using InvoiceGuard.Core.Configuration;

namespace InvoiceGuard.Core.Tests.Fixtures;

public static class TestOptions
{
    public const string Model = "test-model";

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
