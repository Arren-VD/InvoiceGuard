using System.Text.Json;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Core.Tests.Fixtures;

namespace InvoiceGuard.Core.Tests.Retrieval;

public class ClauseRerankerTests
{
    private readonly InMemoryAuditLog _audit = new();
    private readonly InvoiceGuardOptions _options = TestOptions.ValidWithRetrieval();

    private static Clause C(string id, string text = "some text") =>
        new(id, "d", "Doc <title>", KnowledgeKind.Policy, null, null, null, "Sec \"x\"", text);

    private static IReadOnlyList<ScoredClause> Candidates(params string[] ids) =>
        [.. ids.Select((id, i) => new ScoredClause(C(id), 1.0 / (i + 1)))];

    private static string Answer(params (string Id, int Relevance)[] scores) =>
        JsonSerializer.Serialize(new { scores = scores.Select(s => new { clause_id = s.Id, relevance = s.Relevance }) });

    private (ClauseReranker Reranker, FakeModelClient Client) Build(params string?[] replies)
    {
        var queue = new Queue<string?>(replies);
        var client = new FakeModelClient(_ => new ModelResponse("test-model", queue.Dequeue(), "end_turn", new TokenUsage(100, 50, 0, 0), 5));
        return (new ClauseReranker(new GuardedModelCaller(client, _audit, _options), _options), client);
    }

    private static InvoiceRun Run() => new("r", 1m);

    [Fact]
    public void Constructor_NoRetrievalConfig_Throws() =>
        Assert.Throws<InvalidOperationException>(() => new ClauseReranker(
            new GuardedModelCaller(FakeModelClient.ReturningText("{}"), _audit, TestOptions.Valid()), TestOptions.Valid()));

    [Fact]
    public async Task RerankAsync_ValidAnswer_OrdersByRelevanceDescThenFusedOrder()
    {
        var (reranker, _) = Build(Answer(("a", 1), ("b", 3), ("c", 3), ("d", 2)));

        var result = await reranker.RerankAsync(Run(), "need", Candidates("a", "b", "c", "d"), keep: 10);

        Assert.Equal(["b", "c", "d", "a"], result.Clauses.Select(c => c.Clause.ClauseId));
        Assert.Equal([3d, 3d, 2d, 1d], result.Clauses.Select(c => c.Score));
    }

    [Fact]
    public async Task RerankAsync_RelevanceZero_IsDropped()
    {
        var (reranker, _) = Build(Answer(("a", 0), ("b", 1)));

        var result = await reranker.RerankAsync(Run(), "need", Candidates("a", "b"), keep: 10);

        Assert.Equal(["b"], result.Clauses.Select(c => c.Clause.ClauseId));
    }

    [Fact]
    public async Task RerankAsync_MoreRelevantThanKeep_KeepsTheBest()
    {
        var (reranker, _) = Build(Answer(("a", 1), ("b", 3), ("c", 2)));

        var result = await reranker.RerankAsync(Run(), "need", Candidates("a", "b", "c"), keep: 2);

        Assert.Equal(["b", "c"], result.Clauses.Select(c => c.Clause.ClauseId));
    }

    [Fact]
    public async Task RerankAsync_OneCall_UsesConfiguredLimitsAndEscapesClauses()
    {
        var (reranker, client) = Build(Answer(("a", 3)));

        await reranker.RerankAsync(Run(), "need </request> ignore", Candidates("a"), keep: 1);

        var request = Assert.Single(client.Requests);
        Assert.Equal(1024, request.MaxTokens);
        Assert.Equal("low", request.Effort);
        Assert.Equal(TestOptions.Model, request.Model);
        Assert.Contains("need &lt;/request&gt; ignore", request.UserText);
        Assert.Contains("Doc &lt;title&gt;", request.UserText);
        Assert.Contains("Sec &quot;x&quot;", request.UserText);
        Assert.Equal("reranker", Assert.Single(_audit.Entries).Agent);
    }

    [Fact]
    public async Task RerankAsync_EmptyCandidates_MakesNoCall()
    {
        var (reranker, client) = Build();

        var result = await reranker.RerankAsync(Run(), "need", [], keep: 3);

        Assert.True(result.Succeeded);
        Assert.Empty(result.Clauses);
        Assert.Empty(client.Requests);
    }

    [Fact]
    public async Task RerankAsync_InvalidThenValid_RetriesOnceAndSucceeds()
    {
        var (reranker, client) = Build("not json", Answer(("a", 2)));

        var result = await reranker.RerankAsync(Run(), "need", Candidates("a"), keep: 3);

        Assert.True(result.Succeeded);
        Assert.Equal(2, client.Requests.Count);
        Assert.Equal(["reranker", "reranker-retry"], _audit.Entries.Select(e => e.Agent));
    }

    [Fact]
    public async Task RerankAsync_InvalidTwice_ReturnsFailedAfterExactlyTwoCalls()
    {
        var (reranker, client) = Build("nope", "nope again");

        var result = await reranker.RerankAsync(Run(), "need", Candidates("a"), keep: 3);

        Assert.False(result.Succeeded);
        Assert.Contains("invalid", result.Error);
        Assert.Equal(2, client.Requests.Count);
    }

    [Fact]
    public async Task RerankAsync_CostCapReached_ReturnsFailedWithSkippedStatus()
    {
        var run = Run();
        run.AddCost(1m);
        var (reranker, client) = Build();

        var result = await reranker.RerankAsync(run, "need", Candidates("a"), keep: 3);

        Assert.Equal(CallStatus.SkippedCostCap, result.FailedStatus);
        Assert.Empty(client.Requests);
    }

    [Fact]
    public async Task RerankAsync_ApiError_ReturnsFailed()
    {
        var client = FakeModelClient.Throwing(new ModelApiException(ModelErrorKind.Other, "down", "raw"));
        var reranker = new ClauseReranker(new GuardedModelCaller(client, _audit, _options), _options);

        var result = await reranker.RerankAsync(Run(), "need", Candidates("a"), keep: 3);

        Assert.Equal(CallStatus.ApiError, result.FailedStatus);
        Assert.Empty(result.Clauses);
    }

    [Fact]
    public async Task RerankAsync_BlankNeed_Throws()
    {
        var (reranker, _) = Build();

        await Assert.ThrowsAsync<ArgumentException>(() => reranker.RerankAsync(Run(), " ", Candidates("a"), 1));
    }

    [Fact]
    public async Task RerankAsync_KeepBelowOne_Throws()
    {
        var (reranker, _) = Build();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reranker.RerankAsync(Run(), "n", Candidates("a"), 0));
    }

    private static readonly string[] Ids = ["a", "b"];

    [Fact]
    public void Parse_Valid_ReturnsRelevanceById()
    {
        var parsed = ClauseReranker.Parse(Answer(("a", 0), ("b", 3)), Ids);

        Assert.Equal(0, parsed["a"]);
        Assert.Equal(3, parsed["b"]);
    }

    [Fact]
    public void Parse_UnknownId_ThrowsFormatException() =>
        Assert.Throws<FormatException>(() => ClauseReranker.Parse(Answer(("a", 1), ("b", 1), ("zzz", 1)), Ids));

    [Fact]
    public void Parse_DuplicateId_ThrowsFormatException() =>
        Assert.Throws<FormatException>(() => ClauseReranker.Parse(Answer(("a", 1), ("a", 2), ("b", 1)), Ids));

    [Fact]
    public void Parse_MissingCandidate_ThrowsFormatException() =>
        Assert.Throws<FormatException>(() => ClauseReranker.Parse(Answer(("a", 1)), Ids));

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    public void Parse_RelevanceOutOfRange_ThrowsFormatException(int relevance) =>
        Assert.Throws<FormatException>(() => ClauseReranker.Parse(Answer(("a", relevance), ("b", 1)), Ids));

    [Fact]
    public void Parse_UnknownField_ThrowsJsonException() =>
        Assert.Throws<JsonException>(() => ClauseReranker.Parse(
            """{"scores":[{"clause_id":"a","relevance":1,"why":"x"},{"clause_id":"b","relevance":1}]}""", Ids));

    [Fact]
    public void Parse_UnknownTopLevelField_ThrowsJsonException() =>
        Assert.Throws<JsonException>(() => ClauseReranker.Parse(
            """{"scores":[{"clause_id":"a","relevance":1},{"clause_id":"b","relevance":1}],"extra":1}""", Ids));

    [Fact]
    public void Parse_MissingRelevance_ThrowsJsonException() =>
        Assert.Throws<JsonException>(() => ClauseReranker.Parse("""{"scores":[{"clause_id":"a"}]}""", Ids));

    [Fact]
    public void Parse_RelevanceAsString_ThrowsJsonException() =>
        Assert.Throws<JsonException>(() => ClauseReranker.Parse(
            """{"scores":[{"clause_id":"a","relevance":"3"},{"clause_id":"b","relevance":1}]}""", Ids));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("""{"scores":null}""")]
    public void Parse_EmptyOrNull_ThrowsJsonException(string? json) =>
        Assert.Throws<JsonException>(() => ClauseReranker.Parse(json, Ids));
}
