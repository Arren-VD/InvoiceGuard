using System.Text.Json;
using System.Text.Json.Serialization;
using InvoiceGuard.Core.Retrieval;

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
    /// For reading model answers: <see cref="JsonOptions"/>, plus an unknown property is an error instead of being
    /// skipped. Together with <c>[JsonRequired]</c> on the answer DTOs and the default strict number handling (no
    /// numbers in strings), an answer must match its schema's fields and types exactly.
    /// </summary>
    public static readonly JsonSerializerOptions StrictJsonOptions = new(JsonOptions)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>
    /// Escapes angle brackets so text derived from the invoice can't close a delimiting tag such as
    /// &lt;verifier_findings&gt; and pose as part of the prompt.
    /// </summary>
    public static string EscapeForTag(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    /// <summary>
    /// A retrieved clause as a delimited block with its id, for the reranker and the contract check. Clause text comes
    /// from documents someone else may have written, so it is escaped like invoice text, attributes included.
    /// </summary>
    public static string ClauseTag(Clause clause) =>
        $"<clause id=\"{EscapeForAttribute(clause.ClauseId)}\" document=\"{EscapeForAttribute(clause.DocumentTitle)}\" " +
        $"section=\"{EscapeForAttribute(clause.Section)}\">\n{EscapeForTag(clause.Text)}\n</clause>";

    private static string EscapeForAttribute(string text) => EscapeForTag(text).Replace("\"", "&quot;", StringComparison.Ordinal);
}
