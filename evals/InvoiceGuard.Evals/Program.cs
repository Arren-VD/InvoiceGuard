using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using InvoiceGuard.Core;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Data;
using InvoiceGuard.Core.Evals;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

// Eval runner: processes every labelled invoice in evals/cases with the real model and scores it.
//   dotnet run --project evals/InvoiceGuard.Evals [-- <evals-folder>]
// Each case is <name>.expected.json next to its invoice file. The run seeds evals/seed.json into a fresh
// temporary database, writes the scores to evals/results.md and prints a summary.
// This calls the configured model API and spends tokens: about 2 to 4 model calls per invoice.
// Credentials come from the provider's SDK, as for the CLI (GEMINI_API_KEY or ANTHROPIC_API_KEY).

var evalsDir = Path.GetFullPath(args.Length > 0 ? args[0] : "evals");
var casesDir = Path.Combine(evalsDir, "cases");
if (!Directory.Exists(casesDir))
{
    Console.Error.WriteLine($"No cases folder at {casesDir}. Run from the repository root, or pass the evals folder.");
    return 2;
}

var options = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false)
    .AddEnvironmentVariables()
    .Build()
    .GetSection("InvoiceGuard")
    .Get<InvoiceGuardOptions>() ?? throw new InvalidOperationException("Missing 'InvoiceGuard' config section.");

IModelClient modelClient;
try
{
    options.Validate();
    modelClient = ModelClients.Create(options);
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine($"InvoiceGuard evals can't start: {ex.Message}");
    return 2;
}

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
var cancellationToken = cts.Token;

var databasePath = Path.Combine(Path.GetTempPath(), $"invoiceguard-eval-{Guid.NewGuid():N}.db");
var connectionString = $"Data Source={databasePath}";
var scores = new List<EvalCaseScore>();
var started = TimeProvider.System.GetUtcNow();
try
{
    var seed = JsonSerializer.Deserialize<PoSeedData>(
                   await File.ReadAllTextAsync(Path.Combine(evalsDir, "seed.json"), cancellationToken), json)
               ?? throw new InvalidOperationException("evals/seed.json holds no seed data.");
    var poDatabase = new SqlitePoDatabase(connectionString);
    await poDatabase.SeedAsync(seed, cancellationToken);

    var audit = new SqliteAuditLog(connectionString);
    var caller = new GuardedModelCaller(modelClient, audit, options);
    var pipeline = new InvoicePipeline(
        new InvoiceExtractor(caller, options), new InvoiceVerifier(caller, options), poDatabase, audit);

    // Every case has its own invoice number, so one database for the run never triggers the duplicate check.
    foreach (var expectationFile in Directory.EnumerateFiles(casesDir, "*.expected.json").Order(StringComparer.Ordinal))
    {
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
    return 130;
}
finally
{
    SqliteConnection.ClearAllPools();
    File.Delete(databasePath);
}

var summary = EvalSummary.From(scores);
var reportPath = Path.Combine(evalsDir, "results.md");
await File.WriteAllTextAsync(reportPath, Report.Build(options, started, scores, summary), cancellationToken);
Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
    $"Fields {summary.FieldsCorrect}/{summary.FieldsTotal} ({summary.FieldAccuracy:P1}), " +
    $"decisions {summary.DecisionsCorrect}/{summary.Cases}, reason codes {summary.ReasonsCorrect}/{summary.Cases}, " +
    $"cost ${summary.CostUsd:0.0000}. Report: {reportPath}"));
return 0;

/// <summary>Writes the eval results as Markdown.</summary>
internal static class Report
{
    public static string Build(
        InvoiceGuardOptions options, DateTimeOffset started, IReadOnlyList<EvalCaseScore> scores, EvalSummary summary)
    {
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("# Eval results");
        sb.AppendLine();
        sb.AppendLine(string.Create(c, $"Run {started:yyyy-MM-dd HH:mm} UTC with `{options.Provider}` / `{options.Model}`. ") +
                      "Generated by `dotnet run --project evals/InvoiceGuard.Evals`; see [`README.md`](README.md).");
        sb.AppendLine();
        sb.AppendLine("| Measure | Score |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine(c, $"| Extracted fields correct | {summary.FieldsCorrect}/{summary.FieldsTotal} ({summary.FieldAccuracy:P1}) |");
        sb.AppendLine(c, $"| Decision correct (approve or escalate) | {summary.DecisionsCorrect}/{summary.Cases} |");
        sb.AppendLine(c, $"| Decision and reason codes exactly right | {summary.ReasonsCorrect}/{summary.Cases} |");
        sb.AppendLine(c, $"| Model cost for the run | ${summary.CostUsd:0.0000} |");
        sb.AppendLine();
        sb.AppendLine("| Invoice | Fields | Expected | Actual | |");
        sb.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var s in scores)
        {
            sb.AppendLine(c, $"| `{s.File}` | {s.FieldsCorrect}/{s.Fields.Count} | {Outcome(s.ExpectedDecision, s.ExpectedReasons)} | {Outcome(s.ActualDecision, s.ActualReasons)} | {(s.ReasonsCorrect ? "ok" : "**wrong**")} |");
        }

        var wrong = scores.SelectMany(s => s.Fields.Where(f => !f.Correct).Select(f => (s.File, f))).ToList();
        if (wrong.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Wrong fields");
            sb.AppendLine();
            sb.AppendLine("| Invoice | Field | Expected | Extracted |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var (file, f) in wrong)
                sb.AppendLine(c, $"| `{file}` | {f.Field} | {Cell(f.Expected)} | {Cell(f.Actual)} |");
        }
        return sb.ToString();
    }

    private static string Outcome(DecisionOutcome outcome, IReadOnlyList<ReasonCode> reasons) =>
        reasons.Count == 0 ? outcome.ToString() : $"{outcome}: {string.Join(", ", reasons)}";

    private static string Cell(string? value) => value is null ? "null" : value.Replace("|", "\\|", StringComparison.Ordinal);
}
