using InvoiceGuard.Core.Domain;
using InvoiceGuard.Core.Email;
using InvoiceGuard.Core.Extraction;
using InvoiceGuard.Core.Verification;

namespace InvoiceGuard.Core.Pipeline;

/// <summary>What happened to one invoice. <see cref="Extraction"/> and <see cref="Verification"/> are the final pass.</summary>
/// <param name="ReExtracted">True if the verifier found mismatches and the invoice was extracted a second time.</param>
public sealed record PipelineResult(
    string RunId,
    string FileName,
    ExtractionResult Extraction,
    VerificationOutcome? Verification,
    bool ReExtracted,
    Vendor? Vendor,
    Decision Decision,
    VendorEmailDraft? EmailDraft,
    decimal CostUsd);

/// <summary>Where an invoice is in the pipeline. Reported through <see cref="IProgress{T}"/> for UIs and logs.</summary>
public enum PipelineStage { Extracting, Verifying, ReExtracting, ReVerifying, Deciding }
