using System.Text.Json;
using System.Threading.Channels;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Domain;
using InvoiceGuard.Core.Pipeline;
using Microsoft.Extensions.Options;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace InvoiceGuard.Web;

/// <summary>
/// POST /api/invoices: one uploaded invoice through the full pipeline. The answer streams as NDJSON: one
/// <c>{"type":"stage"}</c> line per pipeline stage while it runs, then one <c>{"type":"result"}</c> line. Closing the
/// request cancels the invoice, so no further model calls are made.
/// </summary>
public static class InvoiceEndpoint
{
    /// <summary>
    /// Browsers can't send a custom header cross-site without a CORS preflight, which this app never allows, so
    /// requiring it stops another website from making the browser upload files here (and spend model credit).
    /// </summary>
    public const string RequiredHeader = "X-InvoiceGuard";

    public static async Task<IResult> ProcessAsync(HttpRequest request, InvoicePipeline pipeline,
        InvoiceGuardOptions options, WebOptions web, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (!request.Headers.ContainsKey(RequiredHeader))
            return Problem(StatusCodes.Status403Forbidden, $"Missing the {RequiredHeader} header.");
        var maxUploadBytes = web.MaxUploadBytes;
        if (request.ContentLength > web.MaxRequestBytes)
            return TooLarge(maxUploadBytes);
        if (!request.HasFormContentType)
            return Problem(StatusCodes.Status400BadRequest, "Send the invoice as multipart/form-data in a 'file' field.");

        var form = await request.ReadFormAsync(cancellationToken);
        if (form.Files.GetFile("file") is not { } file || file.Length == 0)
            return Problem(StatusCodes.Status400BadRequest, "No 'file' in the upload.");
        if (file.Length > maxUploadBytes)
            return TooLarge(maxUploadBytes);

        byte[] content;
        await using (var stream = file.OpenReadStream())
        using (var buffer = new MemoryStream((int)file.Length))
        {
            await stream.CopyToAsync(buffer, cancellationToken);
            content = buffer.ToArray();
        }

        if (InvoiceDocument.FromUpload(file.FileName, content) is not { } document)
            return Problem(StatusCodes.Status415UnsupportedMediaType,
                "That file isn't a PDF, PNG, JPEG, WebP or GIF (checked by its content, not its name).");

        var logger = loggerFactory.CreateLogger(nameof(InvoiceEndpoint));
        return new StreamedRun(pipeline, InvoiceRun.Start(options), document, logger);
    }

    /// <summary>Runs the pipeline while writing each stage, then the result, as one JSON line.</summary>
    private sealed class StreamedRun(InvoicePipeline pipeline, InvoiceRun run, InvoiceDocument document, ILogger logger)
        : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var cancellationToken = httpContext.RequestAborted;
            var json = httpContext.RequestServices.GetRequiredService<IOptions<HttpJsonOptions>>().Value.SerializerOptions;
            var response = httpContext.Response;
            response.ContentType = "application/x-ndjson";
            response.Headers.CacheControl = "no-store";

            // Progress callbacks only queue the stage; this method alone writes to the response.
            var stages = Channel.CreateUnbounded<PipelineStage>();
            var progress = new ChannelProgress(stages.Writer);
            logger.LogInformation("Run {RunId}: processing {FileName}", run.RunId, document.FileName);
            var writing = WriteStagesAsync(stages.Reader, response, json, cancellationToken);

            try
            {
                PipelineResult result;
                try
                {
                    result = await pipeline.ProcessAsync(run, document, progress, cancellationToken);
                }
                finally
                {
                    stages.Writer.TryComplete();
                    await writing;
                }

                logger.LogInformation("Run {RunId}: {Outcome}, {CostUsd} USD. {Reasons}", run.RunId,
                    result.Decision.Outcome, result.CostUsd, string.Join("; ", result.Decision.Reasons.Select(r => r.Code)));
                await WriteLineAsync(response, new { type = "result", result }, json, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Run {RunId}: the browser closed the request; processing was cancelled.", run.RunId);
            }
        }

        private async Task WriteStagesAsync(ChannelReader<PipelineStage> stages, HttpResponse response,
            JsonSerializerOptions json, CancellationToken cancellationToken)
        {
            await foreach (var stage in stages.ReadAllAsync(cancellationToken))
            {
                logger.LogInformation("Run {RunId}: {Stage} ({SpentUsd} USD so far)", run.RunId, stage, run.SpentUsd);
                await WriteLineAsync(response, new { type = "stage", stage, costUsd = run.SpentUsd }, json, cancellationToken);
            }
        }

        private static async Task WriteLineAsync(
            HttpResponse response, object line, JsonSerializerOptions json, CancellationToken cancellationToken)
        {
            await response.WriteAsync(JsonSerializer.Serialize(line, json) + "\n", cancellationToken);
            await response.Body.FlushAsync(cancellationToken);
        }
    }

    private sealed class ChannelProgress(ChannelWriter<PipelineStage> writer) : IProgress<PipelineStage>
    {
        public void Report(PipelineStage value) => writer.TryWrite(value);
    }

    private static IResult TooLarge(long maxUploadBytes) =>
        Problem(StatusCodes.Status413PayloadTooLarge, $"The file is larger than {maxUploadBytes / 1024 / 1024} MB.");

    private static IResult Problem(int status, string detail) => Results.Problem(detail: detail, statusCode: status);
}
