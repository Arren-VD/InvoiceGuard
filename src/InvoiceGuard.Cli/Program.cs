using System.Text.Json;
using System.Text.Json.Serialization;
using InvoiceGuard.Core;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Data;
using Microsoft.Extensions.Configuration;

// Local runner.
//   process <file-or-folder>  extract, verify and decide (auto-approve or escalate) for every invoice
//   extract <file-or-folder>  extraction only
//   seed <json-file>          load vendors, POs and auto-approve limits into the database
// Credentials are read by the provider's SDK, never by this program: GEMINI_API_KEY for "gemini",
// `ant auth login` or ANTHROPIC_API_KEY for "anthropic".
// Config: appsettings.json, overridable with INVOICEGUARD__* environment variables.

if (args.Length != 2 || args[0] is not ("process" or "extract" or "seed"))
{
    Console.Error.WriteLine("""
        Usage:
          InvoiceGuard.Cli process <invoice-file-or-folder>
          InvoiceGuard.Cli extract <invoice-file-or-folder>
          InvoiceGuard.Cli seed <seed-data.json>
        """);
    return 2;
}

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false)
    .AddEnvironmentVariables()
    .Build()
    .GetSection("InvoiceGuard");

var connectionString = $"Data Source={config["DatabasePath"] ?? "invoiceguard.db"}";
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    WriteIndented = true,
    Converters = { new JsonStringEnumConverter() },
};

// Ctrl+C stops the batch cleanly: the call in flight is cancelled and no further files are started.
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
var cancellationToken = cts.Token;

if (args[0] == "seed")
{
    var seed = JsonSerializer.Deserialize<PoSeedData>(await File.ReadAllTextAsync(args[1], cancellationToken), json)
               ?? throw new InvalidOperationException($"'{args[1]}' holds no seed data.");
    await new SqlitePoDatabase(connectionString).SeedAsync(seed, cancellationToken);
    Console.Error.WriteLine($"Seeded {seed.Vendors.Count} vendors, {seed.PurchaseOrders.Count} POs and " +
                            $"{seed.AutoApproveLimits.Count} auto-approve limits.");
    return 0;
}

var options = config.Get<InvoiceGuardOptions>() ?? throw new InvalidOperationException("Missing 'InvoiceGuard' config section.");
options.Validate();

var files = Directory.Exists(args[1])
    ? Directory.EnumerateFiles(args[1]).Where(InvoiceDocument.IsSupported).Order().ToList()
    : [args[1]];

IModelClient modelClient = options.Provider switch
{
    "gemini" => new GeminiModelClient(TimeSpan.FromSeconds(options.RequestTimeoutSeconds)),
    "anthropic" => new AnthropicModelClient(TimeSpan.FromSeconds(options.RequestTimeoutSeconds)),
    _ => throw new InvalidOperationException($"Unknown provider '{options.Provider}'."),
};
var audit = new SqliteAuditLog(connectionString);
var caller = new GuardedModelCaller(modelClient, audit, options);
var extractor = new InvoiceExtractor(caller, options);
var pipeline = new InvoicePipeline(extractor, new InvoiceVerifier(caller, options), new SqlitePoDatabase(connectionString), audit);

var exitCode = 0;
foreach (var file in files)
{
    if (cancellationToken.IsCancellationRequested)
    {
        Console.Error.WriteLine("Cancelled; remaining files were not processed.");
        return 130;
    }

    var run = InvoiceRun.Start(options);
    try
    {
        var document = await InvoiceDocument.FromFileAsync(file, cancellationToken);
        if (args[0] == "extract")
        {
            var result = await extractor.ExtractAsync(run, document, cancellationToken: cancellationToken);
            if (result.Status != ExtractionStatus.Succeeded) exitCode = 1;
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
        return 130;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
    {
        // One unreadable file must not stop the rest of the batch.
        Console.Error.WriteLine($"Skipped {Path.GetFileName(file)}: {ex.Message}");
        exitCode = 1;
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        // Per-file boundary (ERR-5): an unexpected error fails this invoice, not the rest of the batch.
        Console.Error.WriteLine($"Failed {Path.GetFileName(file)}: {ex.GetType().Name}: {ex.Message}");
        exitCode = 1;
    }
}
return exitCode;

/// <summary>Writes each pipeline stage to stderr as it starts, so a slow model call doesn't look like a hang.</summary>
internal sealed class StderrProgress(string fileName, InvoiceRun run) : IProgress<PipelineStage>
{
    public void Report(PipelineStage value) =>
        Console.Error.WriteLine($"{fileName}: {value}... ({run.SpentUsd:0.0000} USD so far)");
}
