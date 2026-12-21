using System.Text.Json;
using System.Text.Json.Serialization;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Domain;
using InvoiceGuard.Core.Extraction;
using InvoiceGuard.Core.Pipeline;
using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Infrastructure;
using InvoiceGuard.Infrastructure.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// Local runner. Results go to stdout as JSON, progress and errors to stderr (LOG-3).
//   process <file-or-folder>  extract, verify and decide (auto-approve or escalate) for every invoice
//   extract <file-or-folder>  extraction only
//   seed <json-file>          load vendors, POs and auto-approve limits into the database
//   ingest <folder>           index the contracts and policies in a folder for the contract-terms check
// Credentials are read by the provider's SDK, never by this program: GEMINI_API_KEY for "gemini",
// `ant auth login` or ANTHROPIC_API_KEY for "anthropic".
// Config: invoiceguard.json (in InvoiceGuard.Infrastructure), overridable with InvoiceGuard__* environment variables.

const int ExitOk = 0, ExitFailed = 1, ExitUsage = 2, ExitCancelled = 130;

if (args.Length != 2 || args[0] is not ("process" or "extract" or "seed" or "ingest"))
{
    Console.Error.WriteLine("""
        Usage:
          InvoiceGuard.Cli process <invoice-file-or-folder>
          InvoiceGuard.Cli extract <invoice-file-or-folder>
          InvoiceGuard.Cli seed <seed-data.json>
          InvoiceGuard.Cli ingest <knowledge-folder>
        """);
    return ExitUsage;
}

var (command, target) = (args[0], args[1]);
var configuration = new ConfigurationBuilder()
    .AddInvoiceGuardSettings()
    .AddEnvironmentVariables()
    .Build();
await using var services = new ServiceCollection().AddInvoiceGuard(configuration).BuildServiceProvider();

// Ctrl+C stops the batch cleanly: the call in flight is cancelled and no further files are started.
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
var cancellationToken = cts.Token;

if (command == "seed")
{
    var seed = await PoSeedData.LoadAsync(target, cancellationToken);
    await services.GetRequiredService<SqlitePoDatabase>().SeedAsync(seed, cancellationToken);
    Console.Error.WriteLine($"Seeded {seed.Vendors.Count} vendors, {seed.PurchaseOrders.Count} POs and " +
                            $"{seed.AutoApproveLimits.Count} auto-approve limits.");
    return ExitOk;
}

InvoicePipeline pipeline;
InvoiceGuardOptions options;
try
{
    pipeline = services.GetRequiredService<InvoicePipeline>();
    options = services.GetRequiredService<InvoiceGuardOptions>();
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine($"InvoiceGuard can't start: {ex.Message}");
    return ExitUsage;
}

if (command == "ingest")
{
    if (options.Retrieval is null)
    {
        Console.Error.WriteLine("Ingestion needs the 'Retrieval' section in invoiceguard.json.");
        return ExitUsage;
    }
    IReadOnlyList<KnowledgeDocument> documents;
    try
    {
        documents = await KnowledgeFolder.LoadAsync(target, cancellationToken);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
    {
        Console.Error.WriteLine($"Can't read the knowledge folder: {ex.Message}");
        return ExitFailed;
    }
    var report = await services.GetRequiredService<KnowledgeIngester>()
        .IngestAsync(InvoiceRun.Start(options), documents, cancellationToken);
    Console.Error.WriteLine($"Indexed {documents.Count} documents: {report.Added} added, {report.Updated} updated, " +
                            $"{report.Unchanged} unchanged, {report.Removed} removed ({report.Clauses} clauses written).");
    foreach (var error in report.Errors)
        Console.Error.WriteLine($"  Not indexed: {error}");
    return report.Succeeded ? ExitOk : ExitFailed;
}

var extractor = services.GetRequiredService<InvoiceExtractor>();
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    WriteIndented = true,
    Converters = { new JsonStringEnumConverter() },
};

var files = Directory.Exists(target)
    ? Directory.EnumerateFiles(target).Where(InvoiceDocument.IsSupported).Order(StringComparer.Ordinal).ToList()
    : [target];

var exitCode = ExitOk;
foreach (var file in files)
{
    if (cancellationToken.IsCancellationRequested)
    {
        Console.Error.WriteLine("Cancelled; remaining files were not processed.");
        return ExitCancelled;
    }

    var run = InvoiceRun.Start(options);
    try
    {
        var document = await InvoiceDocument.FromFileAsync(file, cancellationToken);
        if (command == "extract")
        {
            var result = await extractor.ExtractAsync(run, document, cancellationToken: cancellationToken);
            if (result.Status != ExtractionStatus.Succeeded) exitCode = ExitFailed;
            Console.WriteLine(JsonSerializer.Serialize(
                new { file = document.FileName, run.RunId, costUsd = run.SpentUsd, result }, json));
        }
        else
        {
            var progress = new StderrProgress(document.FileName, run);
            var result = await pipeline.ProcessAsync(run, document, progress, cancellationToken);
            Console.Error.WriteLine($"{result.FileName}: {result.Decision.Outcome}" +
                string.Concat(result.Decision.Reasons.Select(r => $"{Environment.NewLine}  - {r.Code}: {r.Message}")));
            Console.WriteLine(JsonSerializer.Serialize(result, json));
        }
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        Console.Error.WriteLine($"Cancelled while processing {Path.GetFileName(file)}; remaining files were not processed.");
        return ExitCancelled;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
    {
        // One unreadable file must not stop the rest of the batch.
        Console.Error.WriteLine($"Skipped {Path.GetFileName(file)}: {ex.Message}");
        exitCode = ExitFailed;
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        // Per-file boundary (ERR-5): an unexpected error fails this invoice, not the rest of the batch.
        Console.Error.WriteLine($"Failed {Path.GetFileName(file)}: {ex.GetType().Name}: {ex.Message}");
        exitCode = ExitFailed;
    }
}
return exitCode;

/// <summary>Writes each pipeline stage to stderr as it starts, so a slow model call doesn't look like a hang.</summary>
internal sealed class StderrProgress(string fileName, InvoiceRun run) : IProgress<PipelineStage>
{
    public void Report(PipelineStage value) =>
        Console.Error.WriteLine($"{fileName}: {value}... ({run.SpentUsd:0.0000} USD so far)");
}
