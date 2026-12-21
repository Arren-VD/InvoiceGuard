using InvoiceGuard.Core.Contracts;
using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Evals.Scoring;

namespace InvoiceGuard.Evals.Tests.Scoring;

public class ContractScoreTests
{
    private static readonly Clause Payment = new("c#4-payment", "c", "Contract", KnowledgeKind.Contract, "V-1", null, null,
        "4. Payment terms", "The Supplier shall allow the Buyer 30 days from the invoice date to pay each invoice.");

    private static readonly Clause Prices = new("c#2-prices", "c", "Contract", KnowledgeKind.Contract, "V-1", null, null,
        "2. Price schedule", "Ergonomic office chair: EUR 189.00 per chair.");

    private static ContractFinding Finding(string clauseId, string quote, bool complies) =>
        new(ContractTerm.PaymentTerms, "due_date", "14 days", clauseId, quote, complies, "why");

    private static ContractCheckOutcome Check(params ContractFinding[] findings) =>
        new(ContractCheckStatus.Completed, findings, [Payment, Prices], [], null);

    [Fact]
    public void ScoreContract_QuoteInCitedClause_IsGrounded()
    {
        var score = EvalScorer.ScoreContract(Check(Finding(Payment.ClauseId, "allow the  buyer 30 DAYS", false)), null);

        Assert.Equal(1, score.Findings);
        Assert.Equal(1, score.GroundedFindings);
    }

    [Fact]
    public void ScoreContract_QuoteFromAnotherClause_IsNotGrounded()
    {
        var score = EvalScorer.ScoreContract(Check(Finding(Payment.ClauseId, "EUR 189.00 per chair", true)), null);

        Assert.Equal(0, score.GroundedFindings);
    }

    [Fact]
    public void ScoreContract_ClauseNotRetrieved_IsNotGrounded()
    {
        var score = EvalScorer.ScoreContract(Check(Finding("other#1", "allow the Buyer 30 days", true)), null);

        Assert.Equal(0, score.GroundedFindings);
    }

    [Fact]
    public void ScoreContract_ViolationCitesExpectedSection_CountsAsCitingExpected()
    {
        var expected = new[] { new CitedSection("c", "4. Payment terms") };

        var score = EvalScorer.ScoreContract(Check(
            Finding(Payment.ClauseId, "allow the Buyer 30 days", complies: false),
            Finding(Prices.ClauseId, "EUR 189.00 per chair", complies: false)), expected);

        Assert.Equal(2, score.Violations);
        Assert.Equal(1, score.CitingExpected);
        Assert.True(score.ExpectedRetrieved);
    }

    [Fact]
    public void ScoreContract_NoExpectation_HasNoContextRecall()
    {
        var score = EvalScorer.ScoreContract(Check(), null);

        Assert.Null(score.ExpectedRetrieved);
        Assert.Equal(0, score.CitingExpected);
    }

    [Fact]
    public void ScoreContract_ExpectedSectionNotRetrieved_ContextRecallFalse()
    {
        var score = EvalScorer.ScoreContract(Check(), [new CitedSection("policy", "3. Surcharges")]);

        Assert.False(score.ExpectedRetrieved);
    }

    [Fact]
    public void ContractSummary_SumsLabelledAndUnlabelledCases()
    {
        static EvalCaseScore Case(ContractScore? contract) =>
            new("f", [], default, default, [], [], 0m, contract);

        var summary = ContractSummary.From([
            Case(new ContractScore(Findings: 2, GroundedFindings: 2, Violations: 0, CitingExpected: 0, ExpectedRetrieved: null)),
            Case(new ContractScore(Findings: 2, GroundedFindings: 1, Violations: 2, CitingExpected: 1, ExpectedRetrieved: true)),
            Case(new ContractScore(Findings: 0, GroundedFindings: 0, Violations: 0, CitingExpected: 0, ExpectedRetrieved: false)),
            Case(null),
        ]);

        Assert.Equal(3, summary.Checks);
        Assert.Equal(4, summary.Findings);
        Assert.Equal(0.75, summary.Faithfulness);
        Assert.Equal(0.5, summary.CitationAccuracy);
        Assert.Equal(0.5, summary.ContextRecall);
    }

    [Fact]
    public void ContractSummary_NoChecks_HasNoRates()
    {
        var summary = ContractSummary.From([]);

        Assert.Null(summary.Faithfulness);
        Assert.Null(summary.CitationAccuracy);
        Assert.Null(summary.ContextRecall);
    }
}
