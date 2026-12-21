using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Web;

/// <summary>
/// The read side of the audit log, for the UI's review queue, decision history and cost report. Read-only, so no
/// custom header is needed: without CORS another site can't read the answers, and <c>AllowedHosts</c> stops DNS
/// rebinding.
/// <list type="bullet">
/// <item><c>GET /api/decisions?outcome=Escalated&amp;limit=50</c>: the latest decisions, newest first.</item>
/// <item><c>GET /api/runs?limit=50</c>: the latest runs with their model calls, tokens and cost.</item>
/// </list>
/// </summary>
public static class AuditEndpoints
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 500;

    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/api/decisions", ListDecisionsAsync);
        app.MapGet("/api/runs", ListRunsAsync);
        return app;
    }

    internal static async Task<IResult> ListDecisionsAsync(string? outcome, int? limit, IAuditQueries audit,
        HttpResponse response, CancellationToken cancellationToken)
    {
        DecisionOutcome? filter = null;
        if (outcome is not null)
        {
            if (!TryParseOutcome(outcome, out var parsed))
                return BadRequest($"outcome must be {string.Join(" or ", Enum.GetNames<DecisionOutcome>())}.");
            filter = parsed;
        }

        if (!IsValidLimit(limit))
            return BadRequest($"limit must be between 1 and {MaxLimit}.");

        response.Headers.CacheControl = "no-store";
        return Results.Ok(await audit.ListDecisionsAsync(filter, limit ?? DefaultLimit, cancellationToken));
    }

    internal static async Task<IResult> ListRunsAsync(int? limit, IAuditQueries audit, HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (!IsValidLimit(limit))
            return BadRequest($"limit must be between 1 and {MaxLimit}.");

        response.Headers.CacheControl = "no-store";
        return Results.Ok(await audit.ListRunCostsAsync(limit ?? DefaultLimit, cancellationToken));
    }

    /// <summary>Accepts only an outcome's exact name, so "1" or "escalated" are refused rather than guessed.</summary>
    internal static bool TryParseOutcome(string value, out DecisionOutcome outcome)
    {
        foreach (var candidate in Enum.GetValues<DecisionOutcome>())
        {
            if (string.Equals(candidate.ToString(), value, StringComparison.Ordinal))
            {
                outcome = candidate;
                return true;
            }
        }

        outcome = default;
        return false;
    }

    private static bool IsValidLimit(int? limit) => limit is null or (>= 1 and <= MaxLimit);

    private static IResult BadRequest(string detail) =>
        Results.Problem(detail: detail, statusCode: StatusCodes.Status400BadRequest);
}
