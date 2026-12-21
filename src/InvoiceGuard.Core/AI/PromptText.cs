using System.Text.Json;

namespace InvoiceGuard.Core.AI;

/// <summary>Helpers the agents share for building prompts and reading structured outputs.</summary>
internal static class PromptText
{
    /// <summary>Model schemas use snake_case property names (NAM-6); the C# records stay Pascal case.</summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>
    /// Escapes angle brackets so text derived from the invoice can't close a delimiting tag such as
    /// &lt;verifier_findings&gt; and pose as part of the prompt.
    /// </summary>
    public static string EscapeForTag(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
}
