using InvoiceGuard.Core;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Cost;

namespace InvoiceGuard.Web;

/// <summary>POST /api/invoices: one uploaded invoice through the full pipeline.</summary>
public static class InvoiceEndpoint
{
    /// <summary>
    /// Browsers can't send a custom header cross-site without a CORS preflight, which this app never allows, so
    /// requiring it stops another website from making the browser upload files here (and spend model credit).
    /// </summary>
    public const string RequiredHeader = "X-InvoiceGuard";

    public static async Task<IResult> ProcessAsync(HttpRequest request, InvoicePipeline pipeline,
        InvoiceGuardOptions options, long maxUploadBytes, ILogger logger, CancellationToken cancellationToken)
    {
        if (!request.Headers.ContainsKey(RequiredHeader))
            return Problem(StatusCodes.Status403Forbidden, $"Missing the {RequiredHeader} header.");
        if (request.ContentLength > maxUploadBytes + 64 * 1024)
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

        var run = InvoiceRun.Start(options);
        var result = await pipeline.ProcessAsync(run, document, cancellationToken);
        logger.LogInformation("Run {RunId} for {FileName}: {Outcome}, {CostUsd} USD",
            result.RunId, result.FileName, result.Decision.Outcome, result.CostUsd);
        return Results.Ok(result);
    }

    private static IResult TooLarge(long maxUploadBytes) =>
        Problem(StatusCodes.Status413PayloadTooLarge, $"The file is larger than {maxUploadBytes / 1024 / 1024} MB.");

    private static IResult Problem(int status, string detail) => Results.Problem(detail: detail, statusCode: status);
}
