using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Cost;

namespace InvoiceGuard.Core.AI;

public enum CallStatus
{
    /// <summary>The model returned a complete answer.</summary>
    Completed,
    /// <summary>The invoice had already reached its cost cap, so no call was made.</summary>
    SkippedCostCap,
    /// <summary>The model declined the request (stop reason "refusal").</summary>
    Refused,
    /// <summary>The answer was cut off by max_tokens.</summary>
    Truncated,
    /// <summary>The API call failed after the SDK's own retries.</summary>
    ApiError,
    /// <summary>
    /// The model answered, but its audit row could not be written. Fails closed: the response is kept on the
    /// result (it was paid for), but the invoice must be escalated because the call is not on record.
    /// </summary>
    AuditFailed,
    /// <summary>
    /// The model answered, but the call's cost could not be estimated (for example a pricing error). Fails
    /// closed like <see cref="AuditFailed"/>: the response is kept, the audit row is still written, the invoice
    /// must be escalated, and the run makes no further calls because its spend is unknown.
    /// </summary>
    CostUnknown,
}

public sealed record CallResult(CallStatus Status, ModelResponse? Response, string? Error);

/// <summary>
/// Wraps every Claude call with the pipeline guardrails from AGENTS.md: check the per-invoice cost cap first,
/// then call, then add the cost to the invoice and write one audit row. No retries here; the SDK retries
/// transient errors itself.
/// </summary>
public sealed class GuardedModelCaller(IModelClient client, IAuditLog audit, InvoiceGuardOptions options, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<CallResult> CallAsync(InvoiceRun run, string agent, ModelRequest request, CancellationToken cancellationToken = default)
    {
        if (run.IsOverCap)
            return new CallResult(CallStatus.SkippedCostCap, null, run.IsCostUnknown
                ? "An earlier call's cost could not be estimated, so this invoice's spend is unknown; not calling the model."
                : $"Cost cap of {run.MaxCostUsd} USD reached ({run.SpentUsd} USD spent); not calling the model.");

        ModelResponse response;
        try
        {
            response = await client.CompleteAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled by the caller (Ctrl+C, a closed browser tab, the per-invoice deadline). The call may still
            // be billed, so it goes on record before the cancellation continues. CancellationToken.None: the
            // caller's token is already cancelled and would skip the write.
            await TryAuditAsync(new ModelCallAudit(
                _clock.GetUtcNow(), run.RunId, agent, request.Model, ServedModel: null,
                0, 0, 0, 0, LatencyMs: 0, EstimatedCostUsd: 0m, Outcome: "cancelled"),
                CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            // An OperationCanceledException the caller didn't ask for is the SDK's per-attempt timeout.
            // ModelApiException already carries a short message for people; its raw detail goes to the audit row.
            var (apiError, outcome) = ex switch
            {
                ModelApiException api => (api.Message, $"api_error: {api.Kind}: {Shorten(api.Detail, 1000)}"),
                OperationCanceledException => (
                    $"The model API timed out (no answer within {options.RequestTimeoutSeconds} s per attempt, " +
                    "after the SDK's retries). The provider may be overloaded; try again later.",
                    $"api_error: timeout: {ex.GetType().Name}"),
                _ => ($"{ex.GetType().Name}: {Shorten(ex.Message, 300)}",
                    $"api_error: {ex.GetType().Name}: {Shorten(ex.Message, 1000)}"),
            };
            var auditError = await TryAuditAsync(new ModelCallAudit(
                _clock.GetUtcNow(), run.RunId, agent, request.Model, ServedModel: null,
                0, 0, 0, 0, LatencyMs: 0, EstimatedCostUsd: 0m, Outcome: outcome),
                cancellationToken);
            // Report the API error first; an audit failure on top of it must not hide it.
            return new CallResult(CallStatus.ApiError, null,
                auditError is null ? apiError : $"{apiError} (also: {auditError})");
        }

        // The call is already paid for: a pricing problem must not skip the audit row below.
        decimal cost;
        string? costError = null;
        try
        {
            cost = CostCalculator.EstimateUsd(response.Model, response.Usage, options.Pricing);
            run.AddCost(cost);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
        {
            cost = 0m;
            costError = $"Could not estimate the cost of this call ({ex.GetType().Name}: {ex.Message}); " +
                        "the invoice's spend is unknown, so no further calls are made.";
            run.MarkCostUnknown();
        }

        var status = response.StopReason switch
        {
            "refusal" => CallStatus.Refused,
            "max_tokens" => CallStatus.Truncated,
            _ => CallStatus.Completed,
        };

        var auditFailure = await TryAuditAsync(new ModelCallAudit(
            _clock.GetUtcNow(), run.RunId, agent, request.Model, response.Model,
            response.Usage.InputTokens, response.Usage.OutputTokens,
            response.Usage.CacheCreationInputTokens, response.Usage.CacheReadInputTokens,
            response.LatencyMs, cost,
            Outcome: costError is null ? response.StopReason : $"cost_error: {response.StopReason}"),
            cancellationToken);
        if (auditFailure is not null)
            return new CallResult(CallStatus.AuditFailed, response,
                costError is null ? auditFailure : $"{auditFailure} (also: {costError})");
        if (costError is not null)
            return new CallResult(CallStatus.CostUnknown, response, costError);

        var error = status switch
        {
            CallStatus.Refused => "The model declined to process this document.",
            CallStatus.Truncated => $"The answer hit max_tokens ({request.MaxTokens}) and is incomplete.",
            _ => null,
        };
        return new CallResult(status, response, error);
    }

    /// <summary>Writes the audit row. Returns null on success, or a description of the failure.</summary>
    private async Task<string?> TryAuditAsync(ModelCallAudit entry, CancellationToken cancellationToken)
    {
        try
        {
            await audit.RecordModelCallAsync(entry, cancellationToken);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return $"Audit log write failed ({ex.GetType().Name}: {ex.Message}); the call is not on record.";
        }
    }

    private static string Shorten(string text, int max) =>
        text.Length <= max ? text : string.Concat(text.AsSpan(0, max), "...");
}
