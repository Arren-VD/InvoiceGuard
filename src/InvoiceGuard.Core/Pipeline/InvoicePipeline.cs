using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Contracts;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Data;
using InvoiceGuard.Core.Domain;
using InvoiceGuard.Core.Email;
using InvoiceGuard.Core.Extraction;
using InvoiceGuard.Core.Policy;
using InvoiceGuard.Core.Verification;

namespace InvoiceGuard.Core.Pipeline;

/// <summary>
/// The fixed pipeline (ARC-4): extract, verify, at most one re-extraction (and its verification) when the
/// verifier finds mismatches, then the contract-terms check (when one is configured), then <see cref="PolicyEngine"/>
/// decides. The contract check only runs on an invoice that is cleanly verified and from a known vendor: anything
/// else escalates already, so its calls would be spent for nothing. Every decision goes to the audit log.
/// Anything that goes wrong escalates the invoice (ERR-4); this method is the per-invoice boundary (ERR-5).
/// An invoice that runs past <see cref="InvoiceRun.TimeLimit"/> is stopped and escalated as <see cref="ReasonCode.TimedOut"/>.
/// </summary>
/// <param name="contractChecker">The contract-terms check; null when config <c>Retrieval</c> is not set.</param>
public sealed class InvoicePipeline(
    InvoiceExtractor extractor,
    InvoiceVerifier verifier,
    IPoDatabase poDatabase,
    IAuditLog audit,
    TimeProvider? clock = null,
    ContractTermsChecker? contractChecker = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Task<PipelineResult> ProcessAsync(
        InvoiceRun run, InvoiceDocument document, CancellationToken cancellationToken = default) =>
        ProcessAsync(run, document, progress: null, cancellationToken);

    public async Task<PipelineResult> ProcessAsync(InvoiceRun run, InvoiceDocument document,
        IProgress<PipelineStage>? progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(document);

        using var deadline = run.TimeLimit is { } limit
            ? new CancellationTokenSource(limit, _clock)
            : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);

        var extraction = ExtractionResult.Fail(ExtractionStatus.Failed, "Not started.");
        VerificationOutcome? verification = null;
        var reExtracted = false;
        Vendor? vendor = null;
        ContractCheckOutcome? contractCheck = null;
        Decision decision;
        try
        {
            (extraction, verification, reExtracted, var suspicious) =
                await ExtractAndVerifyAsync(run, document, progress, linked.Token);
            PolicyInput input;
            (input, vendor) = await BuildPolicyInputAsync(extraction, verification, suspicious, linked.Token);
            contractCheck = await CheckContractAsync(run, input, progress, linked.Token);
            if (contractCheck is not null)
                input = input with
                {
                    ContractCheck = contractCheck,
                    SuspiciousText = Distinct([.. input.SuspiciousText, .. contractCheck.SuspiciousText]),
                };
            progress?.Report(PipelineStage.Deciding);
            decision = PolicyEngine.Decide(input);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            var seconds = run.TimeLimit?.TotalSeconds ?? 0;
            if (extraction.Invoice is null)
                extraction = ExtractionResult.Fail(ExtractionStatus.Failed, "Stopped by the time limit before extraction finished.");
            decision = PolicyEngine.Escalate(ReasonCode.TimedOut,
                $"Stopped after the {seconds:0} s time limit; the model API was too slow. Try again later.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            decision = PolicyEngine.Escalate(ReasonCode.ProcessingError,
                $"Processing failed ({ex.GetType().Name}: {ex.Message}).");
        }

        decision = await RecordAsync(run, document, extraction.Invoice, vendor, decision, cancellationToken);
        var email = VendorEmailDrafter.Draft(decision, extraction.Invoice, vendor);
        return new PipelineResult(run.RunId, document.FileName, extraction, verification, reExtracted, vendor,
            decision, email, run.SpentUsd, contractCheck);
    }

    private async Task<(ExtractionResult, VerificationOutcome?, bool, IReadOnlyList<string>)> ExtractAndVerifyAsync(
        InvoiceRun run, InvoiceDocument document, IProgress<PipelineStage>? progress, CancellationToken cancellationToken)
    {
        var suspicious = new List<string>();
        progress?.Report(PipelineStage.Extracting);
        var extraction = await extractor.ExtractAsync(run, document, cancellationToken: cancellationToken);
        AddSuspicious(suspicious, extraction);
        if (extraction.Status != ExtractionStatus.Succeeded || extraction.Invoice is null)
            return (extraction, null, false, Distinct(suspicious));

        progress?.Report(PipelineStage.Verifying);
        var verification = await verifier.VerifyAsync(run, document, extraction.Invoice, cancellationToken);
        suspicious.AddRange(verification.SuspiciousText);
        if (!verification.NeedsReExtraction || run.IsOverCap)
            return (extraction, verification, false, Distinct(suspicious));

        // The one allowed re-extraction. Its result is verified once more; there is no second retry.
        progress?.Report(PipelineStage.ReExtracting);
        var second = await extractor.ExtractAsync(run, document, verification.BuildCorrectionHint(), cancellationToken);
        AddSuspicious(suspicious, second);
        if (second.Status != ExtractionStatus.Succeeded || second.Invoice is null)
            return (second, verification, true, Distinct(suspicious));

        progress?.Report(PipelineStage.ReVerifying);
        var secondVerification = await verifier.VerifyAsync(run, document, second.Invoice, cancellationToken);
        suspicious.AddRange(secondVerification.SuspiciousText);
        return (second, secondVerification, true, Distinct(suspicious));
    }

    private async Task<(PolicyInput, Vendor?)> BuildPolicyInputAsync(ExtractionResult extraction,
        VerificationOutcome? verification, IReadOnlyList<string> suspicious, CancellationToken cancellationToken)
    {
        var invoice = extraction.Invoice;
        if (extraction.Status != ExtractionStatus.Succeeded || invoice is null)
            return (new PolicyInput(extraction, verification, suspicious, null, null, null, false), null);

        var vendor = await poDatabase.FindVendorAsync(invoice.VendorVatId, invoice.VendorName, cancellationToken);
        var po = string.IsNullOrWhiteSpace(invoice.PoNumber)
            ? null
            : await poDatabase.FindPurchaseOrderAsync(invoice.PoNumber, cancellationToken);
        var limit = invoice.Total is null
            ? null
            : await poDatabase.GetAutoApproveLimitAsync(invoice.Total.Currency, cancellationToken);
        var isDuplicate = vendor is not null && !string.IsNullOrWhiteSpace(invoice.InvoiceNumber)
            && await audit.HasAutoApprovedAsync(vendor.VendorId, invoice.InvoiceNumber, cancellationToken);

        return (new PolicyInput(extraction, verification, suspicious, po, vendor, limit, isDuplicate), vendor);
    }

    /// <summary>
    /// Runs the contract-terms check when one is configured and the invoice could still be approved: extracted,
    /// verified with no error, from a known vendor, and under its cost cap. Null when it doesn't run.
    /// </summary>
    private async Task<ContractCheckOutcome?> CheckContractAsync(InvoiceRun run, PolicyInput input,
        IProgress<PipelineStage>? progress, CancellationToken cancellationToken)
    {
        if (contractChecker is null || input.Extraction.Invoice is not { } invoice || input.Vendor is not { } vendor
            || input.Verification is not { Status: VerificationStatus.Completed } verification
            || verification.Result.HasErrors || run.IsOverCap)
            return null;
        progress?.Report(PipelineStage.CheckingContract);
        return await contractChecker.CheckAsync(run, invoice, vendor.VendorId, cancellationToken);
    }

    /// <summary>Writes the decision to the audit log. An approval that isn't on record becomes an escalation.</summary>
    private async Task<Decision> RecordAsync(InvoiceRun run, InvoiceDocument document, Invoice? invoice,
        Vendor? vendor, Decision decision, CancellationToken cancellationToken)
    {
        try
        {
            await audit.RecordDecisionAsync(new DecisionAudit(_clock.GetUtcNow(), run.RunId, document.FileName,
                vendor?.VendorId, invoice?.VendorName, invoice?.InvoiceNumber, invoice?.Total, decision.Outcome,
                decision.Reasons, run.SpentUsd), cancellationToken);
            return decision;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return PolicyEngine.Escalate(decision, ReasonCode.DecisionNotRecorded,
                $"The decision could not be written to the audit log ({ex.GetType().Name}: {ex.Message}).");
        }
    }

    /// <summary>
    /// Adds what the extractor reported plus what the plain-code scan finds in the extracted text. The scan catches
    /// injected instructions that fooled the model into not reporting them.
    /// </summary>
    private static void AddSuspicious(List<string> suspicious, ExtractionResult extraction)
    {
        suspicious.AddRange(extraction.SuspiciousText);
        if (extraction.Invoice is not null)
            suspicious.AddRange(InjectionScanner.Scan(extraction.Invoice));
    }

    private static IReadOnlyList<string> Distinct(List<string> texts) => [.. texts.Distinct(StringComparer.Ordinal)];
}
