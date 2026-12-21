using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Tests.Fixtures;

namespace InvoiceGuard.Core.Tests.AI;

public class GuardedModelCallerEmbeddingTests
{
    private readonly InMemoryAuditLog _audit = new();
    private readonly InvoiceGuardOptions _options = TestOptions.ValidWithRetrieval();

    private static EmbeddingRequest Request(int texts = 2) => new(TestOptions.EmbeddingModel,
        [.. Enumerable.Range(0, texts).Select(i => $"text {i}")], EmbeddingPurpose.Document, TestOptions.EmbeddingDimensions);

    private GuardedModelCaller Caller(IEmbeddingClient? embeddings, IModelClient? model = null, ModelFallback? fallback = null) =>
        new(model ?? FakeModelClient.ReturningText("{}"), _audit, _options, null, fallback, embeddings);

    [Fact]
    public async Task EmbedAsync_NoEmbeddingClient_ThrowsInvalidOperation()
    {
        var caller = Caller(null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => caller.EmbedAsync(new InvoiceRun("r", 1m), "embed", Request()));
    }

    [Fact]
    public async Task EmbedAsync_RunOverCap_SkipsWithoutCallingClientOrAuditing()
    {
        var client = new FakeEmbeddingClient();
        var run = new InvoiceRun("r", 1m);
        run.AddCost(1m);

        var result = await Caller(client).EmbedAsync(run, "embed", Request());

        Assert.Equal(CallStatus.SkippedCostCap, result.Call.Status);
        Assert.Null(result.Vectors);
        Assert.Empty(client.Requests);
        Assert.Empty(_audit.Entries);
        Assert.Equal(result.Call.Error, result.Error);
    }

    [Fact]
    public async Task EmbedAsync_DailyCallLimitReached_SkipsWithoutCallingClient()
    {
        _options.MaxDailyModelCalls = 1;
        var client = new FakeEmbeddingClient();
        var caller = Caller(client);
        await caller.EmbedAsync(new InvoiceRun("r", 1m), "embed", Request());

        var result = await caller.EmbedAsync(new InvoiceRun("r2", 1m), "embed", Request());

        Assert.Equal(CallStatus.SkippedDailyLimit, result.Call.Status);
        Assert.Null(result.Vectors);
        Assert.Single(client.Requests);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task EmbedAsync_Success_ReturnsVectorsAndWritesExactlyOneAuditRow()
    {
        var client = FakeEmbeddingClient.Returning([[1f, 0f, 0f, 0f], [0f, 1f, 0f, 0f]], inputTokens: 2000);
        var run = new InvoiceRun("run-1", 1m);

        var result = await Caller(client).EmbedAsync(run, "embed-query", Request());

        Assert.Equal(CallStatus.Completed, result.Call.Status);
        Assert.Equal(2, result.Vectors!.Count);
        Assert.Null(result.Error);
        var row = Assert.Single(_audit.Entries);
        Assert.Equal("run-1", row.RunId);
        Assert.Equal("embed-query", row.Agent);
        Assert.Equal(TestOptions.EmbeddingModel, row.RequestedModel);
        Assert.Equal(2000, row.InputTokens);
        Assert.Equal(0, row.OutputTokens);
        Assert.Equal(7, row.LatencyMs);
    }

    [Fact]
    public async Task EmbedAsync_Success_CostIsInputTokensTimesPriceAndAddedToRun()
    {
        var client = FakeEmbeddingClient.Returning([[1f, 0f, 0f, 0f], [0f, 1f, 0f, 0f]], inputTokens: 2000);
        var run = new InvoiceRun("r", 1m);

        await Caller(client).EmbedAsync(run, "embed", Request());

        Assert.Equal(0.0003m, _audit.Entries[0].EstimatedCostUsd);
        Assert.Equal(0.0003m, run.SpentUsd);
    }

    [Fact]
    public async Task EmbedAsync_ClientThrows_ReturnsApiErrorAndAuditsIt()
    {
        var client = FakeEmbeddingClient.Throwing(new ModelApiException(ModelErrorKind.RateLimited, "Slow down.", "429 raw"));

        var result = await Caller(client).EmbedAsync(new InvoiceRun("r", 1m), "embed", Request());

        Assert.Equal(CallStatus.ApiError, result.Call.Status);
        Assert.Null(result.Vectors);
        Assert.Contains("Slow down", result.Error);
        var row = Assert.Single(_audit.Entries);
        Assert.StartsWith("api_error", row.Outcome);
        Assert.Equal(0, row.InputTokens);
    }

    [Fact]
    public async Task EmbedAsync_CallerCancels_AuditsCancelledAndRethrows()
    {
        using var cts = new CancellationTokenSource();
        var client = new FakeEmbeddingClient(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Caller(client).EmbedAsync(new InvoiceRun("r", 1m), "embed", Request(), cts.Token));

        Assert.Equal("cancelled", Assert.Single(_audit.Entries).Outcome);
    }

    [Fact]
    public async Task EmbedAsync_TimeoutNotFromCaller_BecomesApiError()
    {
        var client = FakeEmbeddingClient.Throwing(new OperationCanceledException());

        var result = await Caller(client).EmbedAsync(new InvoiceRun("r", 1m), "embed", Request());

        Assert.Equal(CallStatus.ApiError, result.Call.Status);
        Assert.Equal("api_error: timeout: OperationCanceledException", Assert.Single(_audit.Entries).Outcome);
    }

    [Fact]
    public async Task EmbedAsync_WrongVectorCount_NoVectorsInvalidOutputSetAndStillAudited()
    {
        var client = FakeEmbeddingClient.Returning([[1f, 0f, 0f, 0f]]);
        var run = new InvoiceRun("r", 1m);

        var result = await Caller(client).EmbedAsync(run, "embed", Request(2));

        Assert.Null(result.Vectors);
        Assert.NotNull(result.InvalidOutput);
        Assert.Equal(result.InvalidOutput, result.Error);
        Assert.Single(_audit.Entries);
        Assert.True(run.SpentUsd > 0m);
    }

    [Fact]
    public async Task EmbedAsync_WrongDimension_NoVectorsAndInvalidOutputSet()
    {
        var client = FakeEmbeddingClient.Returning([[1f, 0f, 0f], [1f, 0f, 0f]]);

        var result = await Caller(client).EmbedAsync(new InvoiceRun("r", 1m), "embed", Request(2));

        Assert.Null(result.Vectors);
        Assert.Contains("Vector 0", result.InvalidOutput);
        Assert.Single(_audit.Entries);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public async Task EmbedAsync_NonFiniteValue_NoVectorsAndInvalidOutputSet(float bad)
    {
        var client = FakeEmbeddingClient.Returning([[1f, bad, 0f, 0f]]);

        var result = await Caller(client).EmbedAsync(new InvoiceRun("r", 1m), "embed", Request(1));

        Assert.Null(result.Vectors);
        Assert.NotNull(result.InvalidOutput);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task EmbedAsync_AllZeroVector_NoVectorsAndInvalidOutputSet()
    {
        var client = FakeEmbeddingClient.Returning([[0f, 0f, 0f, 0f]]);

        var result = await Caller(client).EmbedAsync(new InvoiceRun("r", 1m), "embed", Request(1));

        Assert.Null(result.Vectors);
        Assert.NotNull(result.InvalidOutput);
    }

    [Fact]
    public async Task EmbedAsync_ClientFails_DoesNotUseTheFallbackModel()
    {
        var fallbackClient = FakeModelClient.ReturningText("{}");
        var client = FakeEmbeddingClient.Throwing(new ModelApiException(ModelErrorKind.QuotaExhausted, "Out of quota.", "raw"));

        var result = await Caller(client, fallback: new ModelFallback(fallbackClient, "big-model")).EmbedAsync(
            new InvoiceRun("r", 1m), "embed", Request());

        Assert.Equal(CallStatus.ApiError, result.Call.Status);
        Assert.Empty(fallbackClient.Requests);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public void Error_NoVectorsNoDetail_HasGenericMessage()
    {
        var result = new EmbeddingCallResult(new CallResult(CallStatus.ApiError, null, null), null, null);

        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }
}
