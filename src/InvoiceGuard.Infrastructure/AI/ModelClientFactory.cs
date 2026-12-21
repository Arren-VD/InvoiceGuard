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

    /// <summary>
    /// The embedding client from config <c>Retrieval:EmbeddingProvider</c>, or null when retrieval is off. Throws like
    /// <see cref="Create(InvoiceGuardOptions)"/>.
    /// </summary>
    public static IEmbeddingClient? CreateEmbeddingClient(InvoiceGuardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Retrieval is not { } retrieval)
            return null;
        var timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
        return Start<IEmbeddingClient>(retrieval.EmbeddingProvider, () => retrieval.EmbeddingProvider switch
        {
            RetrievalSettings.GeminiEmbeddingProvider => new GeminiEmbeddingClient(timeout),
            _ => throw new InvalidOperationException($"Unknown embedding provider '{retrieval.EmbeddingProvider}'."),
        });
    }

    private static IModelClient Create(string provider, InvoiceGuardOptions options)
    {
        var timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
        return Start<IModelClient>(provider, () => provider switch
        {
            InvoiceGuardOptions.GeminiProvider => new GeminiModelClient(timeout),
            InvoiceGuardOptions.AnthropicProvider => new AnthropicModelClient(timeout),
            _ => throw new InvalidOperationException($"Unknown provider '{provider}'."),
        });
    }

    private static T Start<T>(string provider, Func<T> create)
    {
        try
        {
            return create();
        }
        catch (ArgumentException ex)
        {
            // The Gemini SDK throws ArgumentException when GEMINI_API_KEY isn't set.
            var variable = provider == InvoiceGuardOptions.GeminiProvider ? "GEMINI_API_KEY" : "ANTHROPIC_API_KEY";
            throw new InvalidOperationException(
                $"The {provider} client could not start: {ex.Message} Set {variable} (for example " +
                $"`setx {variable} \"your-key\"`), then open a new terminal or restart Visual Studio so it sees it.", ex);
        }
    }
}
