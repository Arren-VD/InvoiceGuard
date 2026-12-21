using InvoiceGuard.Core.Retrieval;

namespace InvoiceGuard.Core.Contracts;

public enum ContractCheckStatus
{
    /// <summary>Retrieval and the model check ran; or no clause applies, so there was nothing to check.</summary>
    Completed,
    /// <summary>The invoice reached its cost cap before or during the check. Escalate it; don't retry.</summary>
    CostCapReached,
    /// <summary>A daily limit on model calls or spend is reached, or today's usage is unreadable. Escalate.</summary>
    DailyLimitReached,
    /// <summary>Retrieval, reranking or the check failed, or the answer stayed invalid. Escalate.</summary>
    Failed,
}

/// <summary>Which kind of term a finding is about.</summary>
public enum ContractTerm { PaymentTerms, UnitPrice, Surcharge, Other }

/// <summary>
/// One invoice term checked against one clause. <see cref="Quote"/> is verbatim from the cited clause: the parser
/// rejects an answer whose quote is not in the clause, so a finding can't rest on text the model made up.
/// </summary>
/// <param name="InvoiceField">The JSON path of the invoice value, such as <c>due_date</c> or <c>line_items[1].unit_price</c>.</param>
public sealed record ContractFinding(
    ContractTerm Term,
    string InvoiceField,
    string InvoiceValue,
    string ClauseId,
    string Quote,
    bool Complies,
    string Explanation);

/// <summary>
/// What the contract-terms check found. Nothing here approves an invoice: <c>PolicyEngine</c> escalates every finding
/// that does not comply, and any status other than <see cref="ContractCheckStatus.Completed"/>.
/// </summary>
/// <param name="Clauses">The clauses the check read (after reranking), so a reviewer can see what it was based on.</param>
/// <param name="SuspiciousText">Instruction-like text the model found in the invoice data. Never acted on.</param>
public sealed record ContractCheckOutcome(
    ContractCheckStatus Status,
    IReadOnlyList<ContractFinding> Findings,
    IReadOnlyList<Clause> Clauses,
    IReadOnlyList<string> SuspiciousText,
    string? Error)
{
    public IReadOnlyList<ContractFinding> Violations => [.. Findings.Where(f => !f.Complies)];
}
