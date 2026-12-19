using InvoiceGuard.Core.AI;

namespace InvoiceGuard.Core.Cost;

/// <summary>
/// The state of one invoice going through the pipeline: its id in the audit log and what its Claude calls
/// have cost so far. Every agent checks <see cref="IsOverCap"/> before calling Claude.
/// </summary>
/// <param name="timeLimit">Wall-clock limit for the whole invoice (config <c>MaxSecondsPerInvoice</c>); null for none.</param>
public sealed class InvoiceRun(string runId, decimal maxCostUsd, TimeSpan? timeLimit = null)
{
    public string RunId { get; } = runId;
    public decimal MaxCostUsd { get; } = maxCostUsd;
    public TimeSpan? TimeLimit { get; } = timeLimit;
    public decimal SpentUsd { get; private set; }

    /// <summary>True once spend has reached the cap. The invoice must then be escalated, not retried.</summary>
    public bool IsOverCap => IsCostUnknown || SpentUsd >= MaxCostUsd;

    /// <summary>
    /// True when a call's cost could not be estimated. The real spend is unknown, so the run counts as over
    /// its cap: no further calls, and the invoice is escalated.
    /// </summary>
    public bool IsCostUnknown { get; private set; }

    public void MarkCostUnknown() => IsCostUnknown = true;

    public static InvoiceRun Start(InvoiceGuardOptions options) =>
        new(Guid.NewGuid().ToString("N"), options.MaxCostPerInvoiceUsd, TimeSpan.FromSeconds(options.MaxSecondsPerInvoice));

    public void AddCost(decimal usd)
    {
        if (usd < 0) throw new ArgumentOutOfRangeException(nameof(usd), "Cost can't be negative.");
        SpentUsd += usd;
    }
}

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
