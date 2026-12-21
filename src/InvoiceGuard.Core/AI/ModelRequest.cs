using System.Text.Json;
using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.AI;

/// <summary>One structured-output call: documents plus an instruction in, JSON matching <see cref="OutputSchema"/> out.</summary>
public sealed record ModelRequest(
    string Model,
    string SystemPrompt,
    IReadOnlyList<InvoiceDocument> Documents,
    string UserText,
    JsonElement OutputSchema,
    int MaxTokens,
    string Effort);

/// <param name="Model">The model that actually served the call (can differ from the requested one after a fallback).</param>
/// <param name="StopReason">"end_turn", "max_tokens" or "refusal"; each client maps its provider's reasons onto these.</param>
public sealed record ModelResponse(
    string Model,
    string? Text,
    string StopReason,
    TokenUsage Usage,
    long LatencyMs);

public sealed record TokenUsage(long InputTokens, long OutputTokens, long CacheCreationInputTokens, long CacheReadInputTokens);
