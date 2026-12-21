namespace InvoiceGuard.Core.Configuration;

/// <summary>The limits for one agent's model call: output token budget and effort level.</summary>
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
