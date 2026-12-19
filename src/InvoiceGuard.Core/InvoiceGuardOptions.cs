namespace InvoiceGuard.Core;

/// <summary>Settings for the product's model calls. Bound from config (appsettings.json / environment).</summary>
public sealed class InvoiceGuardOptions
{
    /// <summary>Which model API serves the product's calls: "anthropic" or "gemini". The host picks the client from it.</summary>
    public string Provider { get; set; } = "";

    public static readonly IReadOnlySet<string> AllowedProviders =
        new HashSet<string>(["anthropic", "gemini"], StringComparer.Ordinal);

    /// <summary>Model id for all model calls. Comes from config, never from a literal in code.</summary>
    public string Model { get; set; } = "";

    /// <summary>Stop and escalate an invoice once its model calls have cost this much.</summary>
    public decimal MaxCostPerInvoiceUsd { get; set; }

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
        foreach (var (model, price) in Pricing)
        {
            if (price is null || price.InputPerMTok < 0 || price.OutputPerMTok < 0
                || price.CacheWritePerMTok < 0 || price.CacheReadPerMTok < 0)
                throw new InvalidOperationException($"Config 'Pricing:{model}' must have prices of 0 or more.");
        }
    }
}

public sealed class ModelCallSettings
{
    public static readonly IReadOnlySet<string> AllowedEfforts =
        new HashSet<string>(["low", "medium", "high", "xhigh", "max"], StringComparer.Ordinal);

    public int MaxTokens { get; set; }
    public string Effort { get; set; } = "";

    internal void Validate(string section)
    {
        if (MaxTokens <= 0)
            throw new InvalidOperationException($"Config '{section}:MaxTokens' must be greater than 0.");
        if (!AllowedEfforts.Contains(Effort))
            throw new InvalidOperationException(
                $"Config '{section}:Effort' must be one of: {string.Join(", ", AllowedEfforts)}.");
    }
}

public sealed class ModelPricing
{
    public decimal InputPerMTok { get; set; }
    public decimal OutputPerMTok { get; set; }
    public decimal CacheWritePerMTok { get; set; }
    public decimal CacheReadPerMTok { get; set; }
}
