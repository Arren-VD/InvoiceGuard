using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Domain;
using InvoiceGuard.Core.Pipeline;
using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Evals;
using InvoiceGuard.Evals.Scoring;
using InvoiceGuard.Infrastructure;
using InvoiceGuard.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// Eval runner: processes every labelled invoice in evals/cases with the real model and scores it, and scores retrieval
// over the contracts and policies on the labelled queries in evals/retrieval.json.
//   dotnet run --project evals/InvoiceGuard.Evals [-- [<evals-folder>] [--pause <seconds>] [--suite all|invoices|retrieval]]
// Each case is <name>.expected.json next to its invoice file. The run seeds evals/seed.json and indexes the knowledge
// folder named in retrieval.json into a fresh temporary database, writes the scores to evals/results.md and
// evals/retrieval-results.md, and prints a summary.
// This calls the configured model API and spends tokens: about 2 to 6 model calls per invoice and 3 per query. --pause
// waits between invoices and between queries, to stay under a per-minute request quota such as the Gemini free tier's.
// Credentials come from the provider's SDK, as for the CLI (GEMINI_API_KEY or ANTHROPIC_API_KEY).

const int ExitOk = 0, ExitFailed = 1, ExitUsage = 2, ExitCancelled = 130;

if (!EvalArguments.TryParse(args, out var arguments, out var usageError))
{
    Console.Error.WriteLine(usageError);
    return ExitUsage;
}

var evalsDir = Path.GetFullPath(arguments.EvalsFolder);
var casesDir = Path.Combine(evalsDir, "cases");
if (!Directory.Exists(casesDir))
{
    Console.Error.WriteLine($"No cases folder at {casesDir}. Run from the repository root, or pass the evals folder.");
    return ExitUsage;
}

// A fresh database per run, so earlier runs can't trigger the duplicate check.
var databasePath = Path.Combine(Path.GetTempPath(), $"invoiceguard-eval-{Guid.NewGuid():N}.db");
var configuration = new ConfigurationBuilder()
    .AddInvoiceGuardSettings()
    .AddEnvironmentVariables()
    .AddInMemoryCollection([new($"{InvoiceGuardServiceCollectionExtensions.SectionName}:DatabasePath", databasePath)])
    .Build();

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
var cancellationToken = cts.Token;

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
var scores = new List<EvalCaseScore>();
var started = TimeProvider.System.GetUtcNow();
InvoiceGuardOptions options;
string? retrievalReport = null;
try
{
    await using var services = new ServiceCollection().AddInvoiceGuard(configuration).BuildServiceProvider();
    InvoicePipeline pipeline;
    try
    {
        pipeline = services.GetRequiredService<InvoicePipeline>();
        options = services.GetRequiredService<InvoiceGuardOptions>();
    }
    catch (InvalidOperationException ex)
    {
        Console.Error.WriteLine($"InvoiceGuard evals can't start: {ex.Message}");
        return ExitUsage;
    }

    var seed = await PoSeedData.LoadAsync(Path.Combine(evalsDir, "seed.json"), cancellationToken);
    await services.GetRequiredService<SqlitePoDatabase>().SeedAsync(seed, cancellationToken);

    if (options.Retrieval is null && arguments.Suite == EvalSuite.Retrieval)
    {
        Console.Error.WriteLine("The retrieval suite needs the 'Retrieval' section in invoiceguard.json.");
        return ExitUsage;
    }
    if (options.Retrieval is not null)
    {
        var retrievalSet = JsonSerializer.Deserialize<RetrievalSet>(
                               await File.ReadAllTextAsync(Path.Combine(evalsDir, "retrieval.json"), cancellationToken), json)
                           ?? throw new InvalidOperationException("retrieval.json is empty.");
        var documents = await KnowledgeFolder.LoadAsync(Path.Combine(evalsDir, retrievalSet.KnowledgeFolder), cancellationToken);
        var ingestion = await services.GetRequiredService<KnowledgeIngester>()
            .IngestAsync(InvoiceRun.Start(options), documents, cancellationToken);
        Console.Error.WriteLine($"Indexed {documents.Count} knowledge documents ({ingestion.Clauses} clauses).");
        if (!ingestion.Succeeded)
        {
            Console.Error.WriteLine($"Ingestion failed, so the scores would be meaningless: {string.Join("; ", ingestion.Errors)}");
            return ExitFailed;
        }

        if (arguments.Suite != EvalSuite.Invoices)
        {
            var retrievalScores = await new RetrievalEval(services.GetRequiredService<ClauseRetriever>(),
                    services.GetRequiredService<ClauseReranker>(), options)
                .RunAsync(retrievalSet.Queries, arguments.Pause, score => Console.Error.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{score.QueryId} [{score.Mode}]: RR {score.ReciprocalRank:0.00} {score.Error}")), cancellationToken);
            var summaries = RetrievalEval.Modes
                .Select(mode => RetrievalScorer.Summarise(mode, [.. retrievalScores.Where(s => s.Mode == mode)]))
                .ToList();
            var retrievalCost = await services.GetRequiredService<IAuditLog>().GetModelUsageSinceAsync(started, cancellationToken);
            retrievalReport = RetrievalReport.Build(options, started, summaries, retrievalScores, retrievalCost.CostUsd);
            foreach (var s in summaries)
                Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{s.Mode}: MRR {s.MeanReciprocalRank:0.000}, recall@3 {s.MeanRecallAtK[3]:P0}"));
        }
    }

    // Every case has its own invoice number, so one database for the run never triggers the duplicate check.
    var caseFiles = arguments.Suite == EvalSuite.Retrieval
        ? []
        : Directory.EnumerateFiles(casesDir, "*.expected.json").Order(StringComparer.Ordinal).ToList();
    var first = true;
    foreach (var expectationFile in caseFiles)
    {
        if ((!first || retrievalReport is not null) && arguments.Pause > TimeSpan.Zero)
            await Task.Delay(arguments.Pause, cancellationToken);
        first = false;
        var expected = JsonSerializer.Deserialize<EvalExpectation>(
                           await File.ReadAllTextAsync(expectationFile, cancellationToken), json)
                       ?? throw new InvalidOperationException($"{expectationFile} is empty.");
        var document = await InvoiceDocument.FromFileAsync(Path.Combine(casesDir, expected.File), cancellationToken);
        var result = await pipeline.ProcessAsync(InvoiceRun.Start(options), document, progress: null, cancellationToken);
        var score = EvalScorer.Score(expected, result);
        scores.Add(score);
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{score.File}: fields {score.FieldsCorrect}/{score.Fields.Count}, " +
            $"decision {score.ActualDecision} [{string.Join(", ", score.ActualReasons)}] {(score.ReasonsCorrect ? "ok" : "WRONG")}"));
    }
}
catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
{
    Console.Error.WriteLine("Cancelled; no report written.");
    return ExitCancelled;
}
finally
{
    SqliteConnection.ClearAllPools();
    File.Delete(databasePath);
}

if (retrievalReport is not null)
{
    var retrievalPath = Path.Combine(evalsDir, "retrieval-results.md");
    await File.WriteAllTextAsync(retrievalPath, retrievalReport, cancellationToken);
    Console.Error.WriteLine($"Retrieval report: {retrievalPath}");
}
if (arguments.Suite == EvalSuite.Retrieval)
    return ExitOk;

var summary = EvalSummary.From(scores);
var contract = ContractSummary.From(scores);
var reportPath = Path.Combine(evalsDir, "results.md");
await File.WriteAllTextAsync(reportPath, EvalReport.Build(options, started, scores, summary, contract), cancellationToken);
Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
    $"Fields {summary.FieldsCorrect}/{summary.FieldsTotal} ({summary.FieldAccuracy:P1}), " +
    $"decisions {summary.DecisionsCorrect}/{summary.Cases}, reason codes {summary.ReasonsCorrect}/{summary.Cases}, " +
    $"contract findings {contract.Findings} (faithfulness {contract.Faithfulness:P0}), " +
    $"cost ${summary.CostUsd:0.0000}. Report: {reportPath}"));
return ExitOk;
