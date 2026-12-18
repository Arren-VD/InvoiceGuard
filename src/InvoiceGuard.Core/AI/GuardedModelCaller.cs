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
            return new CallResult(CallStatus.SkippedCostCap, null,
                $"Cost cap of {run.MaxCostUsd} USD reached ({run.SpentUsd} USD spent); not calling the model.");

        ModelResponse response;
        try
        {
            response = await client.CompleteAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await audit.RecordModelCallAsync(new ModelCallAudit(
                _clock.GetUtcNow(), run.RunId, agent, request.Model, ServedModel: null,
                0, 0, 0, 0, LatencyMs: 0, EstimatedCostUsd: 0m, Outcome: $"api_error: {ex.GetType().Name}"),
                cancellationToken);
            return new CallResult(CallStatus.ApiError, null, $"{ex.GetType().Name}: {ex.Message}");
        }

        var cost = CostCalculator.EstimateUsd(response.Model, response.Usage, options.Pricing);
        run.AddCost(cost);

        var status = response.StopReason switch
        {
            "refusal" => CallStatus.Refused,
            "max_tokens" => CallStatus.Truncated,
            _ => CallStatus.Completed,
        };

        await audit.RecordModelCallAsync(new ModelCallAudit(
            _clock.GetUtcNow(), run.RunId, agent, request.Model, response.Model,
            response.Usage.InputTokens, response.Usage.OutputTokens,
            response.Usage.CacheCreationInputTokens, response.Usage.CacheReadInputTokens,
            response.LatencyMs, cost, Outcome: response.StopReason), cancellationToken);

        var error = status switch
        {
            CallStatus.Refused => "The model declined to process this document.",
            CallStatus.Truncated => $"The answer hit max_tokens ({request.MaxTokens}) and is incomplete.",
            _ => null,
        };
        return new CallResult(status, response, error);
    }
}
