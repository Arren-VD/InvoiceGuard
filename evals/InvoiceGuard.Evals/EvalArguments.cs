using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace InvoiceGuard.Evals;

/// <summary>The eval runner's command line: an optional evals folder and an optional pause between invoices.</summary>
/// <param name="EvalsFolder">The folder that holds <c>cases/</c> and <c>seed.json</c>; <c>evals</c> by default.</param>
/// <param name="Pause">The wait between two invoices, to stay under a per-minute request quota; zero by default.</param>
internal sealed record EvalArguments(string EvalsFolder, TimeSpan Pause)
{
    public const string Usage = "Usage: dotnet run --project evals/InvoiceGuard.Evals [-- [<evals-folder>] [--pause <seconds>]]";

    private const int MaxPauseSeconds = 600;

    public static bool TryParse(
        IReadOnlyList<string> args, [NotNullWhen(true)] out EvalArguments? parsed, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? folder = null;
        var pauseSeconds = 0;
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

        parsed = new EvalArguments(folder ?? "evals", TimeSpan.FromSeconds(pauseSeconds));
        error = null;
        return true;
    }
}
