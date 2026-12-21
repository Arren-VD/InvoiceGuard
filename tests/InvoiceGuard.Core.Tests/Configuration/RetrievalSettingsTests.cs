using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Tests.Fixtures;

namespace InvoiceGuard.Core.Tests.Configuration;

public class RetrievalSettingsTests
{
    private static InvoiceGuardOptions Options(Action<InvoiceGuardOptions>? change = null, bool rerank = true)
    {
        var options = TestOptions.ValidWithRetrieval(rerank: rerank);
        change?.Invoke(options);
        return options;
    }

    private static void AssertInvalid(Action<InvoiceGuardOptions> change, string expected, bool rerank = true)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Options(change, rerank).Validate());
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Validate_NullRetrieval_IsValid() => TestOptions.Valid().Validate();

    [Fact]
    public void Validate_ValidRetrieval_IsValid() => Options().Validate();

    [Fact]
    public void Validate_UnknownEmbeddingProvider_Throws() =>
        AssertInvalid(o => o.Retrieval!.EmbeddingProvider = "mystery", "EmbeddingProvider");

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Validate_MissingEmbeddingModel_Throws(string model) =>
        AssertInvalid(o => o.Retrieval!.EmbeddingModel = model, "EmbeddingModel");

    [Fact]
    public void Validate_EmbeddingModelWithoutPricing_Throws() =>
        AssertInvalid(o => o.Retrieval!.EmbeddingModel = "unpriced-embed", "unpriced-embed");

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_NonPositiveDimensions_Throws(int dims) =>
        AssertInvalid(o => o.Retrieval!.EmbeddingDimensions = dims, "EmbeddingDimensions");

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(101)]
    public void Validate_BatchSizeOutOfRange_Throws(int size) =>
        AssertInvalid(o => o.Retrieval!.EmbeddingBatchSize = size, "EmbeddingBatchSize");

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void Validate_BatchSizeAtBounds_IsValid(int size) =>
        Options(o => o.Retrieval!.EmbeddingBatchSize = size).Validate();

    [Fact]
    public void Validate_MaxClauseCharsBelow200_Throws() =>
        AssertInvalid(o => o.Retrieval!.MaxClauseChars = 199, "MaxClauseChars");

    [Fact]
    public void Validate_MaxClauseCharsAt200_IsValid() => Options(o => o.Retrieval!.MaxClauseChars = 200).Validate();

    [Fact]
    public void Validate_NonPositiveKeywordCandidates_Throws() =>
        AssertInvalid(o => o.Retrieval!.KeywordCandidates = 0, "KeywordCandidates");

    [Fact]
    public void Validate_NonPositiveVectorCandidates_Throws() =>
        AssertInvalid(o => o.Retrieval!.VectorCandidates = 0, "VectorCandidates");

    [Fact]
    public void Validate_NonPositiveClausesForCheck_Throws() =>
        AssertInvalid(o => o.Retrieval!.ClausesForCheck = 0, "ClausesForCheck");

    [Fact]
    public void Validate_FusedCandidatesBelowClausesForCheck_Throws() =>
        AssertInvalid(o => o.Retrieval!.FusedCandidates = o.Retrieval.ClausesForCheck - 1, "FusedCandidates");

    [Fact]
    public void Validate_FusedCandidatesEqualToClausesForCheck_IsValid() =>
        Options(o => o.Retrieval!.FusedCandidates = o.Retrieval.ClausesForCheck).Validate();

    [Fact]
    public void Validate_RerankOnAndBadRerankerSettings_Throws() =>
        AssertInvalid(o => o.Retrieval!.Reranker.MaxTokens = 0, "Reranker");

    [Fact]
    public void Validate_RerankOnAndBadRerankerEffort_Throws() =>
        AssertInvalid(o => o.Retrieval!.Reranker.Effort = "turbo", "Reranker");

    [Fact]
    public void Validate_RerankOffAndBadRerankerSettings_IsValid() =>
        Options(o => o.Retrieval!.Reranker = new ModelCallSettings(), rerank: false).Validate();

    [Fact]
    public void Validate_RerankOffAndBadContractChecker_Throws() =>
        AssertInvalid(o => o.Retrieval!.ContractChecker.MaxTokens = 0, "ContractChecker", rerank: false);

    [Fact]
    public void Validate_BadContractCheckerEffort_Throws() =>
        AssertInvalid(o => o.Retrieval!.ContractChecker.Effort = "", "ContractChecker");
}
