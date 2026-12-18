using System.Text.Json;
using System.Text.Json.Serialization;
using InvoiceGuard.Core;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Cost;
using Microsoft.Extensions.Configuration;

// Local runner: extracts every invoice in a file or folder and prints the result as JSON.
// Credentials: `ant auth login` or ANTHROPIC_API_KEY (read by the SDK, never by this program).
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

var caller = new GuardedModelCaller(new AnthropicModelClient(), new SqliteAuditLog($"Data Source={auditPath}"), options);
var extractor = new InvoiceExtractor(caller, options);
var json = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

var exitCode = 0;
foreach (var file in files)
{
    var run = InvoiceRun.Start(options);
    InvoiceDocument document;
    try
    {
        document = await InvoiceDocument.FromFileAsync(file);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
    {
        // One unreadable file must not stop the rest of the batch.
        Console.Error.WriteLine($"Skipped {Path.GetFileName(file)}: {ex.Message}");
        exitCode = 1;
        continue;
    }

    var result = await extractor.ExtractAsync(run, document);
    if (result.Status != ExtractionStatus.Succeeded) exitCode = 1;

    Console.WriteLine(JsonSerializer.Serialize(new { file = Path.GetFileName(file), run.RunId, costUsd = run.SpentUsd, result }, json));
}
return exitCode;
