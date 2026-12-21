using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using InvoiceGuard.Core.AI;

namespace InvoiceGuard.Infrastructure.AI;

/// <summary>
/// Calls a local model through Ollama's chat API (<c>POST /api/chat</c>), with plain <see cref="HttpClient"/>, so no
/// extra package. Meant as the fallback for when the hosted model's free quota is used up: it costs nothing and the
/// invoice never leaves the machine. Structured outputs go in <c>format</c> as the JSON schema.
/// </summary>
/// <remarks>
/// Limits, all fail closed: Ollama reads images, not PDFs, so a PDF is rejected before any call. It has no effort
/// setting for most models, so <see cref="ModelRequest.Effort"/> is not sent; <see cref="ModelRequest.MaxTokens"/>
/// becomes <c>num_predict</c>. There are no retries: a local server that is down stays down for the next attempt too.
/// </remarks>
internal sealed class OllamaModelClient(HttpClient http) : IModelClient
{
    /// <summary>The default client. <paramref name="requestTimeout"/> bounds each request.</summary>
    public OllamaModelClient(Uri endpoint, TimeSpan requestTimeout)
        : this(new HttpClient { BaseAddress = endpoint, Timeout = requestTimeout })
    {
    }

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Documents.FirstOrDefault(d => !d.MediaType.StartsWith("image/", StringComparison.Ordinal)) is { } unreadable)
            throw new ModelApiException(ModelErrorKind.BadRequest,
                $"The Ollama model can only read images, not {unreadable.MediaType}.",
                $"unsupported document type {unreadable.MediaType}");

        var stopwatch = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsJsonAsync("api/chat", BuildBody(request), cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new ModelApiException(ModelErrorKind.Other,
                $"Ollama is not reachable at {http.BaseAddress}. Start it (`ollama serve`) or check OllamaEndpoint.",
                $"{ex.GetType().Name}: {ex.Message}", innerException: ex);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            stopwatch.Stop();
            if (!response.IsSuccessStatusCode)
                throw ToModelApiException(response.StatusCode, request.Model, body);
            return ToModelResponse(request, body, stopwatch.ElapsedMilliseconds);
        }
    }

    internal static JsonObject BuildBody(ModelRequest request) => new()
    {
        ["model"] = request.Model,
        ["stream"] = false,
        ["format"] = JsonNode.Parse(request.OutputSchema.GetRawText()),
        ["messages"] = new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt },
            new JsonObject
            {
                ["role"] = "user",
                ["content"] = request.UserText,
                ["images"] = new JsonArray([.. request.Documents.Select(d => (JsonNode)Convert.ToBase64String(d.Content))]),
            }),
        // temperature 0: extraction should be repeatable, not creative.
        ["options"] = new JsonObject { ["num_predict"] = request.MaxTokens, ["temperature"] = 0 },
    };

    internal static ModelResponse ToModelResponse(ModelRequest request, string body, long latencyMs)
    {
        ChatResponse chat;
        try
        {
            chat = JsonSerializer.Deserialize<ChatResponse>(body, JsonOptions)
                   ?? throw new JsonException("The response is JSON null.");
        }
        catch (JsonException ex)
        {
            throw new ModelApiException(ModelErrorKind.Other, "Ollama sent a response that is not valid JSON.",
                $"{ex.Message}: {Shorten(body)}", innerException: ex);
        }

        return new ModelResponse(
            Model: string.IsNullOrWhiteSpace(chat.Model) ? request.Model : chat.Model,
            Text: string.IsNullOrEmpty(chat.Message?.Content) ? null : chat.Message.Content,
            StopReason: ToStopReason(chat),
            Usage: new TokenUsage(chat.PromptEvalCount ?? 0, chat.EvalCount ?? 0, 0, 0),
            LatencyMs: latencyMs);
    }

    /// <summary>Only a normal stop counts as complete; anything else is "refusal", so the invoice is escalated.</summary>
    internal static string ToStopReason(ChatResponse chat) => chat switch
    {
        { Done: true, DoneReason: "stop" } => "end_turn",
        { Done: true, DoneReason: "length" } => "max_tokens",
        _ => "refusal",
    };

    internal static ModelApiException ToModelApiException(HttpStatusCode status, string model, string body)
    {
        var detail = $"{(int)status}: {Shorten(body)}";
        return status switch
        {
            HttpStatusCode.NotFound => new(ModelErrorKind.BadRequest,
                $"Ollama doesn't have the model '{model}'. Run `ollama pull {model}` first.", detail),
            HttpStatusCode.TooManyRequests => new(ModelErrorKind.RateLimited, "Ollama is busy; try again later.", detail),
            >= HttpStatusCode.InternalServerError => new(ModelErrorKind.Overloaded,
                "Ollama failed to answer (it may be out of memory for this model).", detail),
            _ => new(ModelErrorKind.BadRequest, $"Ollama rejected the request ({(int)status}).", detail),
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static string Shorten(string text) => text.Length <= 500 ? text : string.Concat(text.AsSpan(0, 500), "...");

    internal sealed record ChatResponse(
        string? Model, ChatMessage? Message, bool Done, string? DoneReason, long? PromptEvalCount, long? EvalCount);

    internal sealed record ChatMessage(string? Role, string? Content);
}
