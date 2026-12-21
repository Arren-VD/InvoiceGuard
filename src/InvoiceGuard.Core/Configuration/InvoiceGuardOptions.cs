namespace InvoiceGuard.Core.Configuration;

/// <summary>Settings for the product's model calls. Bound from config (<c>invoiceguard.json</c>, overridable from the environment).</summary>
public sealed class InvoiceGuardOptions
{
    public const string AnthropicProvider = "anthropic";
    public const string GeminiProvider = "gemini";

    public static readonly IReadOnlySet<string> AllowedProviders =
        new HashSet<string>([AnthropicProvider, GeminiProvider], StringComparer.Ordinal);

    /// <summary>Which model API serves the product's calls: "anthropic" or "gemini". Infrastructure picks the client from it.</summary>
    public string Provider { get; set; } = "";

    /// <summary>Model id for all model calls. Comes from config, never from a literal in code.</summary>
    public string Model { get; set; } = "";

    /// <summary>The model that takes over when <see cref="Model"/> is unavailable; null for none.</summary>
    public FallbackModelSettings? Fallback { get; set; }

    /// <summary>Retrieval over contracts and policies, and the contract-terms check; null to run without them.</summary>
    public RetrievalSettings? Retrieval { get; set; }

    /// <summary>Stop and escalate an invoice once its model calls have cost this much.</summary>
    public decimal MaxCostPerInvoiceUsd { get; set; }

    /// <summary>
    /// Spend limit for all model calls in one UTC day, across invoices. Once reached, no more calls are made that day
    /// and invoices are escalated as <c>DailyLimitReached</c>.
    /// </summary>
    public decimal MaxDailyCostUsd { get; set; }

    /// <summary>Limit on the number of model calls in one UTC day (failed calls count too), so a free quota lasts.</summary>
    public int MaxDailyModelCalls { get; set; }

    /// <summary>
    /// Deadline for one HTTP attempt to the model API, in seconds. Without it a slow or stuck call waits forever.
    /// The SDK may still retry a timed-out attempt.
    /// </summary>
    public int RequestTimeoutSeconds { get; set; }

    /// <summary>Wall-clock deadline for one invoice, all calls and retries included. Past it, the invoice is escalated.</summary>
    public int MaxSecondsPerInvoice { get; set; }

    public ModelCallSettings Extractor { get; set; } = new();

    public ModelCallSettings Verifier { get; set; } = new();

    /// <summary>
    /// How far a printed amount may differ from the amount the verifier computes (line quantity x unit price,
    /// sum of lines, subtotal + tax) before it is an error. In the invoice's own currency units, e.g. 0.01.
    /// </summary>
    public decimal AmountTolerance { get; set; }

    /// <summary>USD per million tokens, keyed by model id. Used to estimate the cost of each call.</summary>
    public Dictionary<string, ModelPricing> Pricing { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Throws if a setting the pipeline depends on is missing or out of range.</summary>
    public void Validate()
    {
        if (!AllowedProviders.Contains(Provider))
            throw new InvalidOperationException(
                $"Config 'Provider' must be one of: {string.Join(", ", AllowedProviders)}.");
        if (string.IsNullOrWhiteSpace(Model))
            throw new InvalidOperationException("Config 'Model' is required.");
        if (MaxCostPerInvoiceUsd <= 0)
            throw new InvalidOperationException("Config 'MaxCostPerInvoiceUsd' must be greater than 0.");
        if (MaxDailyCostUsd < MaxCostPerInvoiceUsd)
            throw new InvalidOperationException("Config 'MaxDailyCostUsd' must be at least 'MaxCostPerInvoiceUsd'.");
        if (MaxDailyModelCalls <= 0)
            throw new InvalidOperationException("Config 'MaxDailyModelCalls' must be greater than 0.");
        if (RequestTimeoutSeconds <= 0)
            throw new InvalidOperationException("Config 'RequestTimeoutSeconds' must be greater than 0.");
        if (MaxSecondsPerInvoice < RequestTimeoutSeconds)
            throw new InvalidOperationException(
                "Config 'MaxSecondsPerInvoice' must be at least 'RequestTimeoutSeconds'.");
        Extractor.Validate(nameof(Extractor));
        Verifier.Validate(nameof(Verifier));
        if (AmountTolerance < 0)
            throw new InvalidOperationException("Config 'AmountTolerance' must be 0 or more.");
        if (!Pricing.ContainsKey(Model))
            throw new InvalidOperationException($"Config 'Pricing' has no entry for model '{Model}'.");
        ValidateFallback();
        Retrieval?.Validate(Pricing);
        foreach (var (model, price) in Pricing)
        {
            if (price is null || price.InputPerMTok < 0 || price.OutputPerMTok < 0
                || price.CacheWritePerMTok < 0 || price.CacheReadPerMTok < 0)
                throw new InvalidOperationException($"Config 'Pricing:{model}' must have prices of 0 or more.");
        }
    }

    private void ValidateFallback()
    {
        if (Fallback is null)
            return;
        if (!AllowedProviders.Contains(Fallback.Provider))
            throw new InvalidOperationException(
                $"Config 'Fallback:Provider' must be one of: {string.Join(", ", AllowedProviders)}.");
        if (string.IsNullOrWhiteSpace(Fallback.Model))
            throw new InvalidOperationException("Config 'Fallback:Model' is required when 'Fallback' is set.");
        if (Fallback.Provider == Provider && string.Equals(Fallback.Model, Model, StringComparison.Ordinal))
            throw new InvalidOperationException("Config 'Fallback' must name a different model than 'Model'.");
        if (!Pricing.ContainsKey(Fallback.Model))
            throw new InvalidOperationException($"Config 'Pricing' has no entry for fallback model '{Fallback.Model}'.");
    }
}
