using InvoiceGuard.Core.Contracts;
using InvoiceGuard.Core.Domain;
using InvoiceGuard.Core.Extraction;
using InvoiceGuard.Core.Verification;

namespace InvoiceGuard.Core.Policy;

/// <summary>
/// Everything the policy engine decides on. The pipeline fills it in; the engine itself does no I/O.
/// </summary>
/// <param name="Verification">Null when extraction failed and the verifier never ran.</param>
/// <param name="SuspiciousText">Instruction-like text any agent found in the document, across every pass.</param>
/// <param name="PurchaseOrder">The PO the invoice quotes, or null if it quotes none or it isn't in the database.</param>
/// <param name="Vendor">The vendor matched by VAT id or name, or null if unknown.</param>
/// <param name="AutoApproveLimit">The auto-approve limit for the invoice currency, or null if none is set.</param>
/// <param name="IsDuplicate">True if this vendor's invoice number was auto-approved before.</param>
/// <param name="ContractCheck">
/// The contract-terms check, or null when it is switched off (config <c>Retrieval</c> not set) or did not run because
/// the invoice already escalates (failed extraction or verification, unknown vendor).
/// </param>
public sealed record PolicyInput(
    ExtractionResult Extraction,
    VerificationOutcome? Verification,
    IReadOnlyList<string> SuspiciousText,
    PurchaseOrder? PurchaseOrder,
    Vendor? Vendor,
    Money? AutoApproveLimit,
    bool IsDuplicate,
    ContractCheckOutcome? ContractCheck = null);
