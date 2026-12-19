namespace InvoiceGuard.Core.AI;

/// <summary>Builds the <see cref="IModelClient"/> that config <c>Provider</c> names.</summary>
public static class ModelClients
{
    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> with a message a person can act on when the provider is unknown
    /// or its SDK can't start (usually a missing API key). Hosts print it and stop.
    /// </summary>
    public static IModelClient Create(InvoiceGuardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
        try
        {
            return options.Provider switch
            {
                "gemini" => new GeminiModelClient(timeout),
                "anthropic" => new AnthropicModelClient(timeout),
                _ => throw new InvalidOperationException($"Unknown provider '{options.Provider}'."),
            };
        }
        catch (ArgumentException ex)
        {
            // The Gemini SDK throws ArgumentException when GEMINI_API_KEY isn't set.
            var variable = options.Provider == "gemini" ? "GEMINI_API_KEY" : "ANTHROPIC_API_KEY";
            throw new InvalidOperationException(
                $"The {options.Provider} client could not start: {ex.Message} Set {variable} (for example " +
                $"`setx {variable} \"your-key\"`), then open a new terminal or restart Visual Studio so it sees it.", ex);
        }
    }
}
