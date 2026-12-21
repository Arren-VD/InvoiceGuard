using System.Diagnostics;
using System.Text;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Infrastructure.AI;

/// <summary>
/// Calls Claude through the official Anthropic C# SDK. Credentials come from <c>ANTHROPIC_API_KEY</c>
/// or an <c>ant auth login</c> profile; this class never reads, stores or logs a key.
/// The SDK retries transient errors itself, so there is no retry loop here.
/// </summary>
internal sealed class AnthropicModelClient(AnthropicClient client) : IModelClient
{
    // Server-side refusal fallback: if the model declines in a category that has a recommended
    // fallback model, the API re-serves the request on that model inside the same call.
    private const string ServerSideFallbackBeta = "server-side-fallback-2026-07-01";

    /// <summary>The default client. <paramref name="requestTimeout"/> bounds each HTTP attempt.</summary>
    public AnthropicModelClient(TimeSpan requestTimeout) : this(new AnthropicClient { Timeout = requestTimeout }) { }

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken = default)
    {
        var content = new List<BetaContentBlockParam>();
        foreach (var doc in request.Documents)
            content.Add(ToContentBlock(doc));
        content.Add(new BetaTextBlockParam { Text = request.UserText });

        var parameters = new MessageCreateParams
        {
            Model = request.Model,
            MaxTokens = request.MaxTokens,
            System = request.SystemPrompt,
            Messages = [new BetaUserMessageParam { Content = content }],
            OutputConfig = new BetaOutputConfig
            {
                Effort = ParseEffort(request.Effort),
                Format = new BetaJsonOutputFormat
                {
                    Schema = request.OutputSchema.EnumerateObject()
                        .ToDictionary(p => p.Name, p => p.Value.Clone()),
                },
            },
            Betas = [ServerSideFallbackBeta],
            Fallbacks = new Default(),
        };

        var stopwatch = Stopwatch.StartNew();
        BetaMessage message = await client.Beta.Messages.Create(parameters, cancellationToken);
        stopwatch.Stop();

        var text = new StringBuilder();
        foreach (var block in message.Content)
        {
            if (block.TryPickText(out BetaTextBlock? textBlock))
                text.Append(textBlock.Text);
        }

        var usage = message.Usage;
        return new ModelResponse(
            Model: message.Model.Raw(),
            Text: text.Length == 0 ? null : text.ToString(),
            StopReason: message.StopReason?.Raw() ?? "unknown",
            Usage: new TokenUsage(
                usage.InputTokens,
                usage.OutputTokens,
                usage.CacheCreationInputTokens ?? 0,
                usage.CacheReadInputTokens ?? 0),
            LatencyMs: stopwatch.ElapsedMilliseconds);
    }

    private static BetaContentBlockParam ToContentBlock(InvoiceDocument doc)
    {
        var data = Convert.ToBase64String(doc.Content);
        if (doc.IsPdf)
            return new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = data } };

        return new BetaImageBlockParam
        {
            Source = new BetaBase64ImageSource { Data = data, MediaType = doc.MediaType },
        };
    }

    private static Effort ParseEffort(string effort) => effort switch
    {
        "low" => Effort.Low,
        "medium" => Effort.Medium,
        "high" => Effort.High,
        "xhigh" => Effort.Xhigh,
        "max" => Effort.Max,
        _ => throw new ArgumentOutOfRangeException(nameof(effort), effort, "Unknown effort level."),
    };
}
