namespace InvoiceGuard.Core.Configuration;

/// <summary>
/// A second model that takes over when the main one is out of quota, rate-limited or overloaded (config
/// <c>Fallback</c>). Leave the section out to run without one.
/// </summary>
public sealed class FallbackModelSettings
{
    /// <summary>"gemini" or "anthropic". It may be the main provider: a second Gemini model has its own free quota.</summary>
    public string Provider { get; set; } = "";

    /// <summary>The fallback's model id. Needs its own <c>Pricing</c> entry.</summary>
    public string Model { get; set; } = "";
}
