using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Configuration;

namespace InvoiceGuard.Infrastructure.AI;

/// <summary>Builds the <see cref="IModelClient"/> that config <c>Provider</c> names, and the optional fallback.</summary>
public static class ModelClientFactory
{
    /// <summary>
    /// The main client. Throws <see cref="InvalidOperationException"/> with a message a person can act on when the
    /// provider is unknown or its SDK can't start (usually a missing API key). Hosts print it and stop.
    /// </summary>
    public static IModelClient Create(InvoiceGuardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Create(options.Provider, options);
    }

    /// <summary>The fallback from config <c>Fallback</c>, or null when none is set. Throws like <see cref="Create(InvoiceGuardOptions)"/>.</summary>
    public static ModelFallback? CreateFallback(InvoiceGuardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Fallback is { } fallback
            ? new ModelFallback(Create(fallback.Provider, options), fallback.Model)
            : null;
    }

    private static IModelClient Create(string provider, InvoiceGuardOptions options)
    {
        var timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
        try
        {
            return provider switch
            {
                InvoiceGuardOptions.GeminiProvider => new GeminiModelClient(timeout),
                InvoiceGuardOptions.AnthropicProvider => new AnthropicModelClient(timeout),
                InvoiceGuardOptions.OllamaProvider => new OllamaModelClient(OllamaBaseAddress(options.OllamaEndpoint), timeout),
                _ => throw new InvalidOperationException($"Unknown provider '{provider}'."),
            };
        }
        catch (ArgumentException ex)
        {
            // The Gemini SDK throws ArgumentException when GEMINI_API_KEY isn't set.
            var hint = provider switch
            {
                InvoiceGuardOptions.GeminiProvider => KeyHint("GEMINI_API_KEY"),
                InvoiceGuardOptions.AnthropicProvider => KeyHint("ANTHROPIC_API_KEY"),
                _ => "Check OllamaEndpoint and RequestTimeoutSeconds.",
            };
            throw new InvalidOperationException($"The {provider} client could not start: {ex.Message} {hint}", ex);
        }
    }

    private static string KeyHint(string variable) =>
        $"Set {variable} (for example `setx {variable} \"your-key\"`), then open a new terminal or restart Visual Studio so it sees it.";

    /// <summary>The endpoint with a trailing slash, so "api/chat" is added to its path instead of replacing the last part.</summary>
    internal static Uri OllamaBaseAddress(string endpoint) =>
        new(endpoint.EndsWith('/') ? endpoint : endpoint + "/", UriKind.Absolute);
}
