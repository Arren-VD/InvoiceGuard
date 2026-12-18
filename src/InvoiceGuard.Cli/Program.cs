using System.Text.Json;
using System.Text.Json.Serialization;
using InvoiceGuard.Core;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Cost;
using Microsoft.Extensions.Configuration;

// Local runner: extracts every invoice in a file or folder and prints the result as JSON.
// Credentials are read by the provider's SDK, never by this program: GEMINI_API_KEY for "gemini",
// `ant auth login` or ANTHROPIC_API_KEY for "anthropic".
// Config: appsettings.json, overridable with INVOICEGUARD__* environment variables.

if (args.Length != 2 || args[0] != "extract")
{
    Console.Error.WriteLine("Usage: InvoiceGuard.Cli extract <invoice-file-or-folder>");
    return 2;
}

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false)
    .AddEnvironmentVariables()
    .Build()
    .GetSection("InvoiceGuard");

var options = config.Get<InvoiceGuardOptions>() ?? throw new InvalidOperationException("Missing 'InvoiceGuard' config section.");
options.Validate();
var auditPath = config["AuditDatabasePath"] ?? "invoiceguard.db";

var files = Directory.Exists(args[1])
    ? Directory.EnumerateFiles(args[1]).Where(InvoiceDocument.IsSupported).Order().ToList()
    : [args[1]];

IModelClient modelClient = options.Provider switch
{
    "gemini" => new GeminiModelClient(),
    "anthropic" => new AnthropicModelClient(),
    _ => throw new InvalidOperationException($"Unknown provider '{options.Provider}'."),
};
var caller = new GuardedModelCaller(modelClient, new SqliteAuditLog($"Data Source={auditPath}"), options);
var extractor = new InvoiceExtractor(caller, options);
var json = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

// Ctrl+C stops the batch cleanly: the call in flight is cancelled and no further files are started.
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
var cancellationToken = cts.Token;

var exitCode = 0;
foreach (var file in files)
{
    if (cancellationToken.IsCancellationRequested)
    {
        Console.Error.WriteLine("Cancelled; remaining files were not processed.");
        return 130;
    }

    var run = InvoiceRun.Start(options);
    InvoiceDocument document;
    try
    {
        document = await InvoiceDocument.FromFileAsync(file, cancellationToken);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
    {
        // One unreadable file must not stop the rest of the batch.
        Console.Error.WriteLine($"Skipped {Path.GetFileName(file)}: {ex.Message}");
        exitCode = 1;
        continue;
    }

    ExtractionResult result;
    try
    {
        result = await extractor.ExtractAsync(run, document, cancellationToken: cancellationToken);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        Console.Error.WriteLine($"Cancelled while processing {Path.GetFileName(file)}; remaining files were not processed.");
        return 130;
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        // Per-invoice boundary (ERR-5): an unexpected error fails this invoice, not the rest of the batch.
        Console.Error.WriteLine($"Failed {Path.GetFileName(file)}: {ex.GetType().Name}: {ex.Message}");
        exitCode = 1;
        continue;
    }
    if (result.Status != ExtractionStatus.Succeeded) exitCode = 1;

    Console.WriteLine(JsonSerializer.Serialize(new { file = Path.GetFileName(file), run.RunId, costUsd = run.SpentUsd, result }, json));
}
return exitCode;
