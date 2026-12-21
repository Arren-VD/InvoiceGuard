using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Google.GenAI;
using Google.GenAI.Types;
using InvoiceGuard.Core.AI;

namespace InvoiceGuard.Infrastructure.AI;

/// <summary>
/// Calls Gemini through Google's official .NET SDK (<c>Google.GenAI</c>). The SDK reads the key from
/// <c>GEMINI_API_KEY</c>; this class never reads, stores or logs a key. Unlike the Anthropic SDK, this SDK makes a
/// single attempt unless retry options are set, so the default client is built with <see cref="RetryOptions"/>: the
/// SDK then retries server errors (such as "high demand") with exponential backoff. There is no retry loop of our
/// own. A failed attempt returns no usage, so it adds nothing to the invoice's cost. API errors leave this class as
/// <see cref="ModelApiException"/> with a short message a user can act on.
/// </summary>
/// <remarks>
/// Gemini's finish reasons are mapped onto the stop reasons <c>GuardedModelCaller</c> understands. Only a
/// normal stop counts as complete: a blocked prompt, a safety or other stop, or a missing answer becomes
/// "refusal", so the invoice is escalated (fail closed).
/// </remarks>
internal sealed class GeminiModelClient(Client client) : IModelClient
{
    /// <summary>
    /// Retry policy for the default client: 4 attempts in all, on timeouts and server errors, waiting about 2s, 4s
    /// and 8s (plus up to 1s of jitter, capped at 30s) between them. Not on 429: Gemini sends it for a used-up daily
    /// quota too, where retrying only burns time, and its per-minute windows outlast this backoff anyway.
    /// </summary>
    internal static HttpRetryOptions RetryOptions => new()
    {
        Attempts = 4,
        InitialDelay = 2.0,
        MaxDelay = 30.0,
        ExpBase = 2.0,
        Jitter = 1.0,
        HttpStatusCodes = [408, 500, 502, 503, 504],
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
        GenerateContentResponse response;
        try
        {
            response = await client.Models.GenerateContentAsync(
                request.Model, BuildContent(request), BuildConfig(request), cancellationToken);
        }
        catch (ApiException ex)
        {
            throw ToModelApiException(ex.StatusCode, ex.Status, ex.Message, ex);
        }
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

    /// <summary>Translates a Gemini API error into a short, actionable <see cref="ModelApiException"/>.</summary>
    internal static ModelApiException ToModelApiException(int statusCode, string? status, string message, Exception? inner)
    {
        var retryAfter = ParseRetryAfter(message);
        var wait = retryAfter is { } delay ? $" Try again in about {Describe(delay)}." : " Try again later.";
        var isQuota = statusCode == 429
            && (message.Contains("quota", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "RESOURCE_EXHAUSTED", StringComparison.Ordinal));
        var isDaily = message.Contains("per day", StringComparison.OrdinalIgnoreCase)
            || message.Contains("PerDay", StringComparison.Ordinal);

        var (kind, text) = statusCode switch
        {
            429 when isQuota && isDaily => (ModelErrorKind.QuotaExhausted,
                "The Gemini free daily quota for this model is used up." + wait +
                " Or switch to another model (Model and Pricing in invoiceguard.json)."),
            429 when isQuota => (ModelErrorKind.RateLimited, "Gemini's free-tier rate limit was reached." + wait),
            429 => (ModelErrorKind.RateLimited, "Too many requests to Gemini right now." + wait),
            401 or 403 => (ModelErrorKind.Unauthorized,
                "Gemini refused the API key. Check GEMINI_API_KEY and restart the app."),
            404 => (ModelErrorKind.BadRequest, "Gemini doesn't know this model id. Check Model in invoiceguard.json."),
            >= 400 and < 500 => (ModelErrorKind.BadRequest, $"Gemini rejected the request ({statusCode})."),
            >= 500 => (ModelErrorKind.Overloaded, "Gemini is overloaded or failing right now." + wait),
            _ => (ModelErrorKind.Other, "The call to Gemini failed."),
        };
        return new ModelApiException(kind, text, $"{statusCode} {status}: {message}", retryAfter, inner);
    }

    // Gemini says "Please retry in 19h57m49.2s." in the message and "retryDelay":"71869s" in the details.
    private static readonly Regex RetryInText = new(
        @"retry in (?:(\d+)h)?(?:(\d+)m)?(?:(\d+(?:\.\d+)?)s)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex RetryDelay = new(@"""retryDelay""\s*:\s*""(\d+(?:\.\d+)?)s""", RegexOptions.CultureInvariant);

    internal static TimeSpan? ParseRetryAfter(string message)
    {
        var delay = RetryDelay.Match(message);
        if (delay.Success)
            return TimeSpan.FromSeconds(double.Parse(delay.Groups[1].Value, CultureInfo.InvariantCulture));

        var text = RetryInText.Match(message);
        if (!text.Success || text.Length == "retry in ".Length)
            return null;
        static double Part(Group g) => g.Success ? double.Parse(g.Value, CultureInfo.InvariantCulture) : 0;
        return TimeSpan.FromHours(Part(text.Groups[1])) + TimeSpan.FromMinutes(Part(text.Groups[2]))
             + TimeSpan.FromSeconds(Part(text.Groups[3]));
    }

    /// <summary>"20 hours", "5 minutes", "30 seconds": rounded up, because "try again in 0 minutes" helps nobody.</summary>
    internal static string Describe(TimeSpan delay) => delay switch
    {
        { TotalHours: >= 1.5 } => $"{Math.Ceiling(delay.TotalHours).ToString(CultureInfo.InvariantCulture)} hours",
        { TotalMinutes: >= 1.5 } => $"{Math.Ceiling(delay.TotalMinutes).ToString(CultureInfo.InvariantCulture)} minutes",
        _ => $"{Math.Ceiling(Math.Max(1, delay.TotalSeconds)).ToString(CultureInfo.InvariantCulture)} seconds",
    };
}
