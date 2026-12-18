using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Tests.Fixtures;

namespace InvoiceGuard.Core.Tests.AI;

public class GuardedModelCallerTests
{
    private readonly InMemoryAuditLog _audit = new();
    private readonly InvoiceGuardOptions _options = TestOptions.Valid();

    private static ModelRequest Request() => new(
        "test-model", "sys", [], "hi", System.Text.Json.JsonDocument.Parse("{}").RootElement, 100, "low");

    private GuardedModelCaller Caller(IModelClient c) => new(c, _audit, _options);

    [Fact]
    public async Task CallAsync_RunOverCap_ReturnsSkippedWithoutCallingModelOrAuditing()
    {
        var client = FakeModelClient.ReturningText("{}");
        var run = new InvoiceRun("r", 1m);
        run.AddCost(1m);

        var result = await Caller(client).CallAsync(run, "extractor", Request());

        Assert.Equal(CallStatus.SkippedCostCap, result.Status);
        Assert.Empty(client.Requests);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task CallAsync_Success_ReturnsCompletedAndWritesExactlyOneAuditRow()
    {
        var client = FakeModelClient.ReturningText("{}", usage: new TokenUsage(1000, 500, 200, 100));
        var run = new InvoiceRun("run-1", 1m);

        var result = await Caller(client).CallAsync(run, "extractor", Request());

        Assert.Equal(CallStatus.Completed, result.Status);
        var row = Assert.Single(_audit.Entries);
        Assert.Equal("run-1", row.RunId);
        Assert.Equal("extractor", row.Agent);
        Assert.Equal("test-model", row.RequestedModel);
        Assert.Equal("test-model", row.ServedModel);
        Assert.Equal(1000, row.InputTokens);
        Assert.Equal(500, row.OutputTokens);
        Assert.Equal(200, row.CacheCreationInputTokens);
        Assert.Equal(100, row.CacheReadInputTokens);
        Assert.Equal(42, row.LatencyMs);
        Assert.Equal("end_turn", row.Outcome);
        Assert.Equal(0.01128m, row.EstimatedCostUsd);
    }

    [Fact]
    public async Task CallAsync_Success_AddsAuditedCostToRun()
    {
        var run = new InvoiceRun("r", 1m);
        await Caller(FakeModelClient.ReturningText("{}")).CallAsync(run, "extractor", Request());
        Assert.Equal(_audit.Entries[0].EstimatedCostUsd, run.SpentUsd);
        Assert.True(run.SpentUsd > 0);
    }

    [Fact]
    public async Task CallAsync_ServedModelDiffers_PricesByServedModelAndAuditsBoth()
    {
        var client = FakeModelClient.ReturningText("{}", model: "big-model", usage: new TokenUsage(1_000_000, 0, 0, 0));
        var run = new InvoiceRun("r", 100m);

        await Caller(client).CallAsync(run, "extractor", Request());

        var row = Assert.Single(_audit.Entries);
        Assert.Equal("test-model", row.RequestedModel);
        Assert.Equal("big-model", row.ServedModel);
        Assert.Equal(5m, row.EstimatedCostUsd);
    }

    [Theory]
    [InlineData("refusal", CallStatus.Refused)]
    [InlineData("max_tokens", CallStatus.Truncated)]
    [InlineData("end_turn", CallStatus.Completed)]
    [InlineData("stop_sequence", CallStatus.Completed)]
    public async Task CallAsync_StopReason_MapsToStatusAndStillRecordsCostAndAudit(string stop, CallStatus expected)
    {
        var run = new InvoiceRun("r", 100m);
        var result = await Caller(FakeModelClient.ReturningText("{}", stop)).CallAsync(run, "extractor", Request());

        Assert.Equal(expected, result.Status);
        var row = Assert.Single(_audit.Entries);
        Assert.Equal(stop, row.Outcome);
        Assert.True(run.SpentUsd > 0);
    }

    [Fact]
    public async Task CallAsync_ClientThrows_ReturnsApiErrorAndAuditsZeroTokensAndCost()
    {
        var run = new InvoiceRun("r", 1m);
        var result = await Caller(FakeModelClient.Throwing(new HttpRequestException("boom")))
            .CallAsync(run, "extractor", Request());

        Assert.Equal(CallStatus.ApiError, result.Status);
        Assert.Null(result.Response);
        Assert.NotNull(result.Error);
        var row = Assert.Single(_audit.Entries);
        Assert.Equal(0, row.InputTokens);
        Assert.Equal(0, row.OutputTokens);
        Assert.Equal(0, row.CacheCreationInputTokens);
        Assert.Equal(0, row.CacheReadInputTokens);
        Assert.Equal(0m, row.EstimatedCostUsd);
        Assert.Null(row.ServedModel);
        Assert.StartsWith("api_error", row.Outcome);
        Assert.Equal(0m, run.SpentUsd);
    }

    [Fact]
    public async Task CallAsync_ClientThrowsCancellation_Propagates()
    {
        var run = new InvoiceRun("r", 1m);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Caller(FakeModelClient.Throwing(new OperationCanceledException())).CallAsync(run, "extractor", Request()));
        Assert.Empty(_audit.Entries);
    }
}
