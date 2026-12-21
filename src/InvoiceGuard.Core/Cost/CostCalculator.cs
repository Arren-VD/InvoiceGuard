using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Configuration;

namespace InvoiceGuard.Core.Cost;

/// <summary>Turns a call's token usage into an estimated USD cost from the configured prices.</summary>
public static class CostCalculator
{
    private const decimal TokensPerMillion = 1_000_000m;

    /// <summary>
    /// Estimates the USD cost of one call from its token usage. If the serving model has no configured price
    /// (for example after a server-side fallback), the highest configured rates are used so the cap errs on the
    /// safe side.
    /// </summary>
    public static decimal EstimateUsd(string model, TokenUsage usage, IReadOnlyDictionary<string, ModelPricing> pricing)
    {
        if (pricing.Count == 0)
            throw new InvalidOperationException("No model pricing configured.");

        var price = pricing.TryGetValue(model, out var known) ? known : HighestRates(pricing.Values);

        return (usage.InputTokens * price.InputPerMTok
              + usage.OutputTokens * price.OutputPerMTok
              + usage.CacheCreationInputTokens * price.CacheWritePerMTok
              + usage.CacheReadInputTokens * price.CacheReadPerMTok) / TokensPerMillion;
    }

    private static ModelPricing HighestRates(IEnumerable<ModelPricing> all)
    {
        var list = all.ToList();
        return new ModelPricing
        {
            InputPerMTok = list.Max(p => p.InputPerMTok),
            OutputPerMTok = list.Max(p => p.OutputPerMTok),
            CacheWritePerMTok = list.Max(p => p.CacheWritePerMTok),
            CacheReadPerMTok = list.Max(p => p.CacheReadPerMTok),
        };
    }
}
