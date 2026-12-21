namespace InvoiceGuard.Core.Configuration;

/// <summary>
/// A second model that takes over when the main one is out of quota, rate-limited or overloaded (config
/// <c>Fallback</c>). Leave the section out to run without one.
/// </summary>
public sealed class FallbackModelSettings
{
    /// <summary>"gemini", "anthropic" or "ollama".</summary>
    public string Provider { get; set; } = "";

    /// <summary>The fallback's model id. Needs its own <c>Pricing</c> entry (0 for a local model).</summary>
    public string Model { get; set; } = "";
}
