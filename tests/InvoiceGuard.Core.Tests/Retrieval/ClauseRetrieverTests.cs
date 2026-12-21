using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Core.Tests.Fixtures;

namespace InvoiceGuard.Core.Tests.Retrieval;

public class ClauseRetrieverTests
{
    private readonly InMemoryAuditLog _audit = new();
    private readonly InMemoryKnowledgeIndex _index = new();
    private readonly InvoiceGuardOptions _options = TestOptions.ValidWithRetrieval();
    private readonly FakeEmbeddingClient _embeddings = new();

    private ClauseRetriever Retriever(FakeEmbeddingClient? embeddings = null) =>
        new(_index, new GuardedModelCaller(FakeModelClient.ReturningText("{}"), _audit, _options, null, null, embeddings ?? _embeddings),
            _options);

    private static Clause C(string id, string? vendor = null) => new(id, "d", "T",
        vendor is null ? KnowledgeKind.Policy : KnowledgeKind.Contract, vendor, null, null, "S", "text " + id);

    private static IReadOnlyList<ScoredClause> Hits(params string[] ids) => [.. ids.Select((id, i) => new ScoredClause(C(id), 10 - i))];

    private static readonly ClauseFilter Filter = new("V1", new DateOnly(2026, 3, 1));

    private static InvoiceRun Run() => new("r", 1m);

    [Fact]
    public void Constructor_NoRetrievalConfig_Throws() =>
        Assert.Throws<InvalidOperationException>(() => new ClauseRetriever(_index,
            new GuardedModelCaller(FakeModelClient.ReturningText("{}"), _audit, TestOptions.Valid()), TestOptions.Valid()));

    [Fact]
    public async Task SearchAsync_KeywordMode_MakesNoEmbeddingCall()
    {
        _index.KeywordResults["q"] = Hits("a", "b");

        var result = await Retriever().SearchAsync(Run(), ["q"], Filter, RetrievalMode.Keyword);

        Assert.Empty(_embeddings.Requests);
        Assert.Empty(_audit.Entries);
        Assert.Equal(["a", "b"], result.Clauses.Select(c => c.Clause.ClauseId));
        Assert.Empty(_index.VectorSearches);
    }

    [Fact]
    public async Task SearchAsync_VectorMode_EmbedsAllQueriesInOneQueryCallAndSkipsKeywords()
    {
        var result = await Retriever().SearchAsync(Run(), ["one", "two", "three"], Filter, RetrievalMode.Vector);

        var request = Assert.Single(_embeddings.Requests);
        Assert.Equal(["one", "two", "three"], request.Texts);
        Assert.Equal(EmbeddingPurpose.Query, request.Purpose);
        Assert.Equal(3, _index.VectorSearches.Count);
        Assert.Empty(_index.KeywordSearches);
        Assert.True(result.Succeeded);
        Assert.Single(_audit.Entries);
        Assert.Equal("embed-query", _audit.Entries[0].Agent);
    }

    [Fact]
    public async Task SearchAsync_Hybrid_FusesKeywordAndVectorLists()
    {
        _index.KeywordResults["q"] = Hits("a", "b");
        _index.VectorResults[1f] = Hits("c", "b");

        var result = await Retriever().SearchAsync(Run(), ["q"], Filter);

        Assert.Equal("b", result.Clauses[0].Clause.ClauseId);
        Assert.Equal(3, result.Clauses.Count);
        Assert.Equal(TestOptions.EmbeddingModel, _index.VectorSearches[0].Model);
        Assert.Equal(5, _index.VectorSearches[0].Limit);
        Assert.Equal(5, _index.KeywordSearches[0].Limit);
    }

    [Fact]
    public async Task SearchAsync_Hybrid_ReturnsAtMostFusedCandidates()
    {
        _options.Retrieval!.FusedCandidates = 3;
        _index.KeywordResults["q"] = Hits("a", "b", "c", "d", "e");

        var result = await Retriever().SearchAsync(Run(), ["q"], Filter);

        Assert.Equal(3, result.Clauses.Count);
    }

    [Fact]
    public async Task SearchAsync_BlankQueries_AreIgnored()
    {
        _index.KeywordResults["real"] = Hits("a");

        var result = await Retriever().SearchAsync(Run(), ["", "  ", "real"], Filter);

        Assert.Equal(["real"], _embeddings.Requests.Single().Texts);
        Assert.Equal(["real"], _index.KeywordSearches.Select(s => s.Query));
        Assert.Single(result.Clauses);
    }

    [Fact]
    public async Task SearchAsync_NoQueries_ReturnsEmptySuccessWithoutAnyCall()
    {
        var result = await Retriever().SearchAsync(Run(), [" "], Filter);

        Assert.True(result.Succeeded);
        Assert.Empty(result.Clauses);
        Assert.Empty(_embeddings.Requests);
        Assert.Empty(_index.KeywordSearches);
    }

    [Fact]
    public async Task SearchAsync_EmbeddingFails_ReturnsFailedWithTheCallsStatus()
    {
        var failing = FakeEmbeddingClient.Throwing(new ModelApiException(ModelErrorKind.Other, "boom", "raw"));

        var result = await Retriever(failing).SearchAsync(Run(), ["q"], Filter);

        Assert.False(result.Succeeded);
        Assert.Equal(CallStatus.ApiError, result.FailedStatus);
        Assert.Empty(result.Clauses);
        Assert.Contains("boom", result.Error);
    }

    [Fact]
    public async Task SearchAsync_CostCapReached_FailsWithSkippedCostCap()
    {
        var run = Run();
        run.AddCost(1m);

        var result = await Retriever().SearchAsync(run, ["q"], Filter);

        Assert.Equal(CallStatus.SkippedCostCap, result.FailedStatus);
        Assert.Empty(_embeddings.Requests);
    }

    [Fact]
    public async Task SearchAsync_InvalidVectors_ReturnsFailed()
    {
        var bad = FakeEmbeddingClient.Returning([[0f, 0f, 0f, 0f]]);

        var result = await Retriever(bad).SearchAsync(Run(), ["q"], Filter);

        Assert.False(result.Succeeded);
        Assert.Empty(result.Clauses);
    }

    [Fact]
    public async Task SearchAsync_Filter_IsPassedToTheIndex()
    {
        await Retriever().SearchAsync(Run(), ["q"], Filter);

        Assert.Equal(Filter, _index.KeywordSearches.Single().Filter);
        Assert.Equal(Filter, _index.VectorSearches.Single().Filter);
    }

    [Fact]
    public async Task SearchAsync_OtherVendorsClause_NeverReturned()
    {
        _index.KeywordResults["q"] = [new ScoredClause(C("secret", "V2"), 10), new ScoredClause(C("mine", "V1"), 9)];

        var result = await Retriever().SearchAsync(Run(), ["q"], Filter, RetrievalMode.Keyword);

        Assert.Equal(["mine"], result.Clauses.Select(c => c.Clause.ClauseId));
    }
}
