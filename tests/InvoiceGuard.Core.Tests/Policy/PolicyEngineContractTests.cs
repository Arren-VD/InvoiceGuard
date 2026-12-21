using InvoiceGuard.Core.Contracts;
using InvoiceGuard.Core.Domain;
using InvoiceGuard.Core.Extraction;
using InvoiceGuard.Core.Policy;
using InvoiceGuard.Core.Verification;

namespace InvoiceGuard.Core.Tests.Policy;

public class PolicyEngineContractTests
{
    private static Money Eur(decimal a) => new(a, "EUR");

    private static readonly Vendor Acme = new("V1", "Acme BV", "BE 0123.456.789", "ap@acme.example", true);

    private static PolicyInput GoodInput(ContractCheckOutcome? check = null) => new(
        new ExtractionResult(ExtractionStatus.Succeeded,
            new Invoice("INV-1", new DateOnly(2026, 3, 1), null, "Acme BV", "be0123456789", "PO-1", "EUR",
                [new LineItem("Widget", 2m, Eur(50m), 21m, Eur(100m))], Eur(100m), Eur(21m), Eur(121m)), [], null),
        new VerificationOutcome(VerificationStatus.Completed, new VerificationResult([]), [], [], null),
        [], new PurchaseOrder("PO-1", "V1", "EUR", [], Eur(500m)), Acme, Eur(1000m), false, check);

    private static ContractFinding Finding(bool complies, string explanation = "The invoice allows 45 days.") => new(
        ContractTerm.PaymentTerms, "due_date", "2026-04-15", "contract-v1#payment", "Payment is due within 30 days", complies, explanation);

    private static ContractCheckOutcome Outcome(ContractCheckStatus status = ContractCheckStatus.Completed,
        string? error = null, params ContractFinding[] findings) => new(status, findings, [], [], error);

    [Fact]
    public void Decide_NoContractCheck_AutoApproves()
    {
        var d = PolicyEngine.Decide(GoodInput(null));

        Assert.Equal(DecisionOutcome.AutoApproved, d.Outcome);
        Assert.Empty(d.Reasons);
    }

    [Fact]
    public void Decide_CompletedWithOnlyCompliantFindings_AutoApproves()
    {
        var d = PolicyEngine.Decide(GoodInput(Outcome(findings: Finding(true))));

        Assert.Equal(DecisionOutcome.AutoApproved, d.Outcome);
        Assert.Empty(d.Reasons);
    }

    [Fact]
    public void Decide_CompletedWithNoFindings_AutoApproves() =>
        Assert.Equal(DecisionOutcome.AutoApproved, PolicyEngine.Decide(GoodInput(Outcome())).Outcome);

    [Fact]
    public void Decide_Violation_EscalatesWithClauseIdAndQuoteInMessage()
    {
        var d = PolicyEngine.Decide(GoodInput(Outcome(findings: Finding(false))));

        Assert.Equal(DecisionOutcome.Escalated, d.Outcome);
        var reason = Assert.Single(d.Reasons);
        Assert.Equal(ReasonCode.ContractTermsViolation, reason.Code);
        Assert.Contains("contract-v1#payment", reason.Message);
        Assert.Contains("Payment is due within 30 days", reason.Message);
        Assert.Contains("due_date", reason.Message);
    }

    [Fact]
    public void Decide_TwoViolationsAndOneCompliant_GivesTwoReasons()
    {
        var d = PolicyEngine.Decide(GoodInput(Outcome(findings: [Finding(false), Finding(true), Finding(false)])));

        Assert.Equal(2, d.Reasons.Count(r => r.Code == ReasonCode.ContractTermsViolation));
    }

    [Theory]
    [InlineData(ContractCheckStatus.CostCapReached, ReasonCode.CostCapReached)]
    [InlineData(ContractCheckStatus.DailyLimitReached, ReasonCode.DailyLimitReached)]
    [InlineData(ContractCheckStatus.Failed, ReasonCode.ContractCheckIncomplete)]
    public void Decide_CheckNotCompleted_EscalatesWithMatchingReason(ContractCheckStatus status, ReasonCode expected)
    {
        var d = PolicyEngine.Decide(GoodInput(Outcome(status, "it broke")));

        Assert.Equal(DecisionOutcome.Escalated, d.Outcome);
        var reason = Assert.Single(d.Reasons);
        Assert.Equal(expected, reason.Code);
        Assert.Contains("it broke", reason.Message);
    }

    [Fact]
    public void Decide_FailedCheckWithoutError_StillEscalates()
    {
        var d = PolicyEngine.Decide(GoodInput(Outcome(ContractCheckStatus.Failed)));

        Assert.Equal(ReasonCode.ContractCheckIncomplete, Assert.Single(d.Reasons).Code);
    }

    [Fact]
    public void Decide_LongViolationQuoteAndExplanation_AreShortened()
    {
        var finding = Finding(false, new string('e', 2000)) with { Quote = new string('q', 2000) };

        var d = PolicyEngine.Decide(GoodInput(Outcome(findings: finding)));

        Assert.True(d.Reasons[0].Message.Length < 1500);
    }
}
