namespace InvoiceGuard.Core;

/// <summary>Settings for the product's Claude calls. Bound from config (appsettings.json / environment).</summary>
public sealed class InvoiceGuardOptions
{
    /// <summary>Model id for all Claude calls. Comes from config, never from a literal in code.</summary>
    public string Model { get; set; } = "";

    /// <summary>Stop and escalate an invoice once its Claude calls have cost this much.</summary>
    public decimal MaxCostPerInvoiceUsd { get; set; }

    public ModelCallSettings Extractor { get; set; } = new();

    /// <summary>USD per million tokens, keyed by model id. Used to estimate the cost of each call.</summary>
    public Dictionary<string, ModelPricing> Pricing { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Throws if a setting the pipeline depends on is missing or out of range.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Model))
            throw new InvalidOperationException("Config 'Model' is required.");
        if (MaxCostPerInvoiceUsd <= 0)
            throw new InvalidOperationException("Config 'MaxCostPerInvoiceUsd' must be greater than 0.");
        if (Extractor.MaxTokens <= 0)
            throw new InvalidOperationException("Config 'Extractor:MaxTokens' must be greater than 0.");
        if (!ModelCallSettings.AllowedEfforts.Contains(Extractor.Effort))
            throw new InvalidOperationException(
                $"Config 'Extractor:Effort' must be one of: {string.Join(", ", ModelCallSettings.AllowedEfforts)}.");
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
}

public sealed class ModelPricing
{
    public decimal InputPerMTok { get; set; }
    public decimal OutputPerMTok { get; set; }
    public decimal CacheWritePerMTok { get; set; }
    public decimal CacheReadPerMTok { get; set; }
}
