namespace InvoiceGuard.Core.Tests.Fixtures;

public static class TestOptions
{
    public const string Model = "test-model";

    public static InvoiceGuardOptions Valid(decimal cap = 1m) => new()
    {
        Model = Model,
        MaxCostPerInvoiceUsd = cap,
        Extractor = new ModelCallSettings { MaxTokens = 4096, Effort = "medium" },
        Pricing = new Dictionary<string, ModelPricing>(StringComparer.OrdinalIgnoreCase)
        {
            [Model] = new ModelPricing { InputPerMTok = 3m, OutputPerMTok = 15m, CacheWritePerMTok = 3.75m, CacheReadPerMTok = 0.3m },
            ["big-model"] = new ModelPricing { InputPerMTok = 5m, OutputPerMTok = 25m, CacheWritePerMTok = 6.25m, CacheReadPerMTok = 0.5m },
        },
    };
}
