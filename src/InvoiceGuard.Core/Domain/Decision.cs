namespace InvoiceGuard.Core.Domain;

public enum DecisionOutcome { AutoApproved, Escalated }

/// <summary>Why an invoice was escalated. The code decides whether the vendor is asked to fix something.</summary>
public enum ReasonCode
{
    ExtractionFailed,
    CostCapReached,
    /// <summary>A daily limit on model calls or spend (config <c>MaxDailyModelCalls</c>, <c>MaxDailyCostUsd</c>) is reached.</summary>
    DailyLimitReached,
    VerificationIncomplete,
    /// <summary>A plain-code check found a problem in the document itself (missing field, sums that don't add up).</summary>
    DocumentProblem,
    /// <summary>The model pass says the extracted data differs from the document.</summary>
    ExtractionMismatch,
    SuspiciousText,
    MissingPoNumber,
    UnknownPo,
    UnknownVendor,
    VendorNotApproved,
    VendorMismatch,
    CurrencyMismatch,
    OverPoTotal,
    NoApprovalLimit,
    OverApprovalLimit,
    DuplicateInvoice,
    /// <summary>A term on the invoice (price, payment period, fee) breaks a cited clause of the contract or a policy.</summary>
    ContractTermsViolation,
    /// <summary>The contract-terms check could not run to the end (retrieval, reranking or the model call failed).</summary>
    ContractCheckIncomplete,
    ProcessingError,
    /// <summary>The invoice ran past its time limit (config <c>MaxSecondsPerInvoice</c>), usually a slow model API.</summary>
    TimedOut,
    DecisionNotRecorded,
}

public sealed record DecisionReason(ReasonCode Code, string Message);

/// <summary>
/// The final approve/escalate decision. Only <c>PolicyEngine</c> (plain code) produces one. An approval has no
/// reasons; an escalation has at least one.
/// </summary>
public sealed record Decision(DecisionOutcome Outcome, IReadOnlyList<DecisionReason> Reasons);
