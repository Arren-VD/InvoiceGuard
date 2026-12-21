using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace InvoiceGuard.Evals;

/// <summary>Which evals to run: the invoices through the whole pipeline, the retrieval set on its own, or both.</summary>
internal enum EvalSuite { All, Invoices, Retrieval }

/// <summary>The eval runner's command line: an optional evals folder, a pause between model-heavy steps and a suite.</summary>
/// <param name="EvalsFolder">The folder that holds <c>cases/</c> and <c>seed.json</c>; <c>evals</c> by default.</param>
/// <param name="Pause">The wait between two invoices or queries, to stay under a per-minute request quota; zero by default.</param>
/// <param name="Suite">The evals to run; all by default.</param>
internal sealed record EvalArguments(string EvalsFolder, TimeSpan Pause, EvalSuite Suite = EvalSuite.All)
{
    public const string Usage = "Usage: dotnet run --project evals/InvoiceGuard.Evals [-- [<evals-folder>] [--pause <seconds>] [--suite all|invoices|retrieval]]";

    private const int MaxPauseSeconds = 600;

    public static bool TryParse(
        IReadOnlyList<string> args, [NotNullWhen(true)] out EvalArguments? parsed, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? folder = null;
        var pauseSeconds = 0;
        var suite = EvalSuite.All;
        parsed = null;
        for (var i = 0; i < args.Count; i++)
        {
            if (string.Equals(args[i], "--pause", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Count
                    || !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out pauseSeconds)
                    || pauseSeconds > MaxPauseSeconds)
                {
                    error = $"--pause takes a whole number of seconds from 0 to {MaxPauseSeconds}. {Usage}";
                    return false;
                }

                i++;
            }
            else if (string.Equals(args[i], "--suite", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Count || ParseSuite(args[i + 1]) is not { } chosen)
                {
                    error = $"--suite takes all, invoices or retrieval. {Usage}";
                    return false;
                }

                suite = chosen;
                i++;
            }
            else if (args[i].StartsWith("--", StringComparison.Ordinal) || folder is not null)
            {
                error = $"Unexpected argument '{args[i]}'. {Usage}";
                return false;
            }
            else
            {
                folder = args[i];
            }
        }

        parsed = new EvalArguments(folder ?? "evals", TimeSpan.FromSeconds(pauseSeconds), suite);
        error = null;
        return true;
    }

    private static EvalSuite? ParseSuite(string value) => value switch
    {
        "all" => EvalSuite.All,
        "invoices" => EvalSuite.Invoices,
        "retrieval" => EvalSuite.Retrieval,
        _ => null,
    };
}
