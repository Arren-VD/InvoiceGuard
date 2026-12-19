using System.Diagnostics;
using System.Text;
using Google.GenAI;
using Google.GenAI.Types;

namespace InvoiceGuard.Core.AI;

/// <summary>
/// Calls Gemini through Google's official .NET SDK (<c>Google.GenAI</c>). The SDK reads the key from
/// <c>GEMINI_API_KEY</c>; this class never reads, stores or logs a key. Unlike the Anthropic SDK, this SDK makes a
/// single attempt unless retry options are set, so the default client is built with <see cref="RetryOptions"/>: the
/// SDK then retries rate limits and server errors (such as "high demand") with exponential backoff. There is no
/// retry loop of our own. A failed attempt returns no usage, so it adds nothing to the invoice's cost.
/// </summary>
/// <remarks>
/// Gemini's finish reasons are mapped onto the stop reasons <see cref="GuardedModelCaller"/> understands. Only a
/// normal stop counts as complete: a blocked prompt, a safety or other stop, or a missing answer becomes
/// "refusal", so the invoice is escalated (fail closed).
/// </remarks>
public sealed class GeminiModelClient(Client client) : IModelClient
{
    /// <summary>
    /// Retry policy for the default client: 4 attempts in all, on timeouts, rate limits and server errors, waiting
    /// about 2s, 4s and 8s (plus up to 1s of jitter, capped at 30s) between them.
    /// </summary>
    internal static HttpRetryOptions RetryOptions => new()
    {
        Attempts = 4,
        InitialDelay = 2.0,
        MaxDelay = 30.0,
        ExpBase = 2.0,
        Jitter = 1.0,
        HttpStatusCodes = [408, 429, 500, 502, 503, 504],
    };

    /// <summary>The default client. <paramref name="requestTimeout"/> bounds each HTTP attempt; the SDK has no timeout of its own.</summary>
    public GeminiModelClient(TimeSpan requestTimeout)
        : this(new Client(httpOptions: new HttpOptions
        {
            RetryOptions = RetryOptions,
            Timeout = checked((int)requestTimeout.TotalMilliseconds),
        }))
    {
    }

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        GenerateContentResponse response = await client.Models.GenerateContentAsync(
            request.Model, BuildContent(request), BuildConfig(request), cancellationToken);
        stopwatch.Stop();
        return ToModelResponse(request, response, stopwatch.ElapsedMilliseconds);
    }

    internal static Content BuildContent(ModelRequest request)
    {
        var parts = new List<Part>();
        foreach (var doc in request.Documents)
            parts.Add(new Part { InlineData = new Blob { Data = doc.Content, MimeType = doc.MediaType } });
        parts.Add(new Part { Text = request.UserText });
        return new Content { Role = "user", Parts = parts };
    }

    internal static GenerateContentConfig BuildConfig(ModelRequest request) => new()
    {
        SystemInstruction = new Content { Parts = [new Part { Text = request.SystemPrompt }] },
        MaxOutputTokens = request.MaxTokens,
        ResponseMimeType = "application/json",
        ResponseJsonSchema = request.OutputSchema,
        ThinkingConfig = new ThinkingConfig { ThinkingLevel = ToThinkingLevel(request.Effort) },
    };

    internal static ModelResponse ToModelResponse(ModelRequest request, GenerateContentResponse response, long latencyMs)
    {
        var candidate = response.Candidates is { Count: > 0 } candidates ? candidates[0] : null;
        var usage = response.UsageMetadata;
        long cached = usage?.CachedContentTokenCount ?? 0;
        return new ModelResponse(
            Model: string.IsNullOrWhiteSpace(response.ModelVersion) ? request.Model : response.ModelVersion,
            Text: AnswerText(candidate),
            StopReason: ToStopReason(response, candidate),
            Usage: new TokenUsage(
                InputTokens: Math.Max(0, (usage?.PromptTokenCount ?? 0) - cached),
                // Thinking tokens are billed as output.
                OutputTokens: (usage?.CandidatesTokenCount ?? 0) + (usage?.ThoughtsTokenCount ?? 0),
                CacheCreationInputTokens: 0,
                CacheReadInputTokens: cached),
            LatencyMs: latencyMs);
    }

    private static string? AnswerText(Candidate? candidate)
    {
        var text = new StringBuilder();
        foreach (var part in candidate?.Content?.Parts ?? [])
        {
            if (part.Thought != true && part.Text is not null)
                text.Append(part.Text);
        }
        return text.Length == 0 ? null : text.ToString();
    }

    internal static string ToStopReason(GenerateContentResponse response, Candidate? candidate)
    {
        if (response.PromptFeedback?.BlockReason is not null || candidate is null)
            return "refusal";
        if (candidate.FinishReason == FinishReason.Stop)
            return "end_turn";
        if (candidate.FinishReason == FinishReason.MaxTokens)
            return "max_tokens";
        return "refusal";
    }

    // Gemini Flash models accept low, medium and high, so the two highest effort levels map to high.
    internal static ThinkingLevel ToThinkingLevel(string effort) => effort switch
    {
        "low" => ThinkingLevel.Low,
        "medium" => ThinkingLevel.Medium,
        "high" or "xhigh" or "max" => ThinkingLevel.High,
        _ => throw new ArgumentOutOfRangeException(nameof(effort), effort, "Unknown effort level."),
    };
}
