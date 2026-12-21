using InvoiceGuard.Core.Configuration;

namespace InvoiceGuard.Core.Cost;

/// <summary>
/// The state of one invoice going through the pipeline: its id in the audit log and what its model calls
/// have cost so far. <c>GuardedModelCaller</c> checks <see cref="IsOverCap"/> before every call.
/// </summary>
/// <param name="timeLimit">Wall-clock limit for the whole invoice (config <c>MaxSecondsPerInvoice</c>); null for none.</param>
public sealed class InvoiceRun(string runId, decimal maxCostUsd, TimeSpan? timeLimit = null)
{
    public string RunId { get; } = runId;
    public decimal MaxCostUsd { get; } = maxCostUsd;
    public TimeSpan? TimeLimit { get; } = timeLimit;
    public decimal SpentUsd { get; private set; }

    /// <summary>True once spend has reached the cap. The invoice must then be escalated, not retried.</summary>
    public bool IsOverCap => IsCostUnknown || SpentUsd >= MaxCostUsd;

    /// <summary>
    /// True when a call's cost could not be estimated. The real spend is unknown, so the run counts as over
    /// its cap: no further calls, and the invoice is escalated.
    /// </summary>
    public bool IsCostUnknown { get; private set; }

    public void MarkCostUnknown() => IsCostUnknown = true;

    public static InvoiceRun Start(InvoiceGuardOptions options) =>
        new(Guid.NewGuid().ToString("N"), options.MaxCostPerInvoiceUsd, TimeSpan.FromSeconds(options.MaxSecondsPerInvoice));

    public void AddCost(decimal usd)
    {
        if (usd < 0) throw new ArgumentOutOfRangeException(nameof(usd), "Cost can't be negative.");
        SpentUsd += usd;
    }
}
