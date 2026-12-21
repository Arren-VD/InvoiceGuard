using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Configuration;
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
    public async Task CallAsync_CallerCancels_PropagatesAndRecordsCancelledCall()
    {
        var run = new InvoiceRun("r", 1m);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Caller(FakeModelClient.Throwing(new OperationCanceledException(cts.Token)))
                .CallAsync(run, "extractor", Request(), cts.Token));
        Assert.Equal("cancelled", Assert.Single(_audit.Entries).Outcome);
    }

    [Fact]
    public async Task CallAsync_CallerCancels_CancelledRowHasZeroTokensAndCost()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Caller(FakeModelClient.Throwing(new OperationCanceledException(cts.Token)))
                .CallAsync(new InvoiceRun("run-9", 1m), "verifier", Request(), cts.Token));

        var row = Assert.Single(_audit.Entries);
        Assert.Equal("run-9", row.RunId);
        Assert.Equal("verifier", row.Agent);
        Assert.Equal(0, row.InputTokens);
        Assert.Equal(0, row.OutputTokens);
        Assert.Equal(0, row.CacheCreationInputTokens);
        Assert.Equal(0, row.CacheReadInputTokens);
        Assert.Equal(0m, row.EstimatedCostUsd);
    }

    [Fact]
    public async Task CallAsync_CallerCancels_WritesAuditRowWithUncancelledToken()
    {
        var log = new TokenRecordingAuditLog();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CallerWith(FakeModelClient.Throwing(new OperationCanceledException(cts.Token)), log)
                .CallAsync(new InvoiceRun("r", 1m), "extractor", Request(), cts.Token));

        Assert.False(log.TokenWasCancelled);
        Assert.Equal(1, log.Writes);
    }

    [Fact]
    public async Task CallAsync_CallerCancelsAndAuditWriteFails_StillThrowsCancellation()
    {
        var log = new ThrowingAuditLog(new InvalidOperationException("db locked"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CallerWith(FakeModelClient.Throwing(new OperationCanceledException(cts.Token)), log)
                .CallAsync(new InvoiceRun("r", 1m), "extractor", Request(), cts.Token));

        Assert.Equal(1, log.Attempts);
    }

    [Fact]
    public async Task CallAsync_ClientTimesOutWithoutCallerCancel_ReturnsApiErrorMentioningTimeout()
    {
        var result = await Caller(FakeModelClient.Throwing(new OperationCanceledException()))
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.ApiError, result.Status);
        Assert.Null(result.Response);
        Assert.Contains("timed out", result.Error);
    }

    [Fact]
    public async Task CallAsync_ClientTimesOutWithoutCallerCancel_AuditsApiErrorRowWithZeroCost()
    {
        var run = new InvoiceRun("r", 1m);

        await Caller(FakeModelClient.Throwing(new OperationCanceledException())).CallAsync(run, "extractor", Request());

        var row = Assert.Single(_audit.Entries);
        Assert.StartsWith("api_error", row.Outcome);
        Assert.Equal(0m, row.EstimatedCostUsd);
        Assert.Equal(0m, run.SpentUsd);
    }

    [Fact]
    public async Task CallAsync_ClientThrowsTaskCanceledWithoutCallerCancel_ReturnsApiErrorMentioningTimeout()
    {
        var result = await Caller(FakeModelClient.Throwing(new TaskCanceledException("attempt timed out")))
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.ApiError, result.Status);
        Assert.Contains("timed out", result.Error);
        Assert.StartsWith("api_error", Assert.Single(_audit.Entries).Outcome);
    }

    [Fact]
    public async Task CallAsync_TimeoutAndAuditWriteFails_ReturnsApiErrorMentioningTimeoutAndAudit()
    {
        var log = new ThrowingAuditLog(new InvalidOperationException("db locked"));

        var result = await CallerWith(FakeModelClient.Throwing(new OperationCanceledException()), log)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.ApiError, result.Status);
        Assert.Contains("timed out", result.Error);
        Assert.Contains("db locked", result.Error);
    }

    private sealed class TokenRecordingAuditLog : IAuditLog
    {
        public int Writes { get; private set; }
        public bool TokenWasCancelled { get; private set; }

        public Task RecordModelCallAsync(ModelCallAudit entry, CancellationToken cancellationToken = default)
        {
            Writes++;
            TokenWasCancelled = cancellationToken.IsCancellationRequested;
            return Task.CompletedTask;
        }

        public Task RecordDecisionAsync(DecisionAudit entry, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<bool> HasAutoApprovedAsync(string vendorId, string invoiceNumber, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<ModelUsage> GetModelUsageSinceAsync(DateTimeOffset since, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModelUsage(0, 0m));
    }

    private static GuardedModelCaller CallerWith(IModelClient c, IAuditLog log) => new(c, log, TestOptions.Valid());

    [Fact]
    public async Task CallAsync_AuditWriteThrows_ReturnsAuditFailedWithoutThrowing()
    {
        var log = new ThrowingAuditLog(new InvalidOperationException("db locked"));
        var run = new InvoiceRun("r", 1m);

        var result = await CallerWith(FakeModelClient.ReturningText("{}"), log).CallAsync(run, "extractor", Request());

        Assert.Equal(CallStatus.AuditFailed, result.Status);
        Assert.Equal(1, log.Attempts);
    }

    [Fact]
    public async Task CallAsync_AuditWriteThrows_KeepsResponseAndMentionsAuditInError()
    {
        var log = new ThrowingAuditLog(new InvalidOperationException("db locked"));
        var result = await CallerWith(FakeModelClient.ReturningText("{\"a\":1}"), log)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.NotNull(result.Response);
        Assert.Equal("{\"a\":1}", result.Response!.Text);
        Assert.NotNull(result.Error);
        Assert.Contains("audit", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("db locked", result.Error);
    }

    [Fact]
    public async Task CallAsync_AuditWriteThrows_StillAddsCostToRun()
    {
        var log = new ThrowingAuditLog(new InvalidOperationException("x"));
        var run = new InvoiceRun("r", 1m);

        await CallerWith(FakeModelClient.ReturningText("{}"), log).CallAsync(run, "extractor", Request());

        Assert.True(run.SpentUsd > 0);
    }

    [Theory]
    [InlineData("refusal")]
    [InlineData("max_tokens")]
    public async Task CallAsync_AuditWriteThrowsOnRefusalOrTruncation_ReturnsAuditFailed(string stop)
    {
        var log = new ThrowingAuditLog(new InvalidOperationException("x"));

        var result = await CallerWith(FakeModelClient.ReturningText("{}", stop), log)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.AuditFailed, result.Status);
        Assert.NotNull(result.Response);
    }

    [Fact]
    public async Task CallAsync_ApiAndAuditBothThrow_ReturnsApiErrorWithBothMessages()
    {
        var log = new ThrowingAuditLog(new InvalidOperationException("db locked"));

        var result = await CallerWith(FakeModelClient.Throwing(new HttpRequestException("boom")), log)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.ApiError, result.Status);
        Assert.Null(result.Response);
        Assert.StartsWith("HttpRequestException: boom", result.Error);
        Assert.Contains("audit", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CallAsync_ApiThrowsAndAuditSucceeds_ErrorHasNoAuditMention()
    {
        var result = await Caller(FakeModelClient.Throwing(new HttpRequestException("boom")))
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal("HttpRequestException: boom", result.Error);
    }

    [Fact]
    public async Task CallAsync_AuditThrowsCancellationAfterSuccess_Propagates()
    {
        var log = new ThrowingAuditLog(new OperationCanceledException());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CallerWith(FakeModelClient.ReturningText("{}"), log).CallAsync(new InvoiceRun("r", 1m), "extractor", Request()));
    }

    [Fact]
    public async Task CallAsync_ApiThrowsAndAuditThrowsCancellation_Propagates()
    {
        var log = new ThrowingAuditLog(new OperationCanceledException());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CallerWith(FakeModelClient.Throwing(new HttpRequestException("boom")), log)
                .CallAsync(new InvoiceRun("r", 1m), "extractor", Request()));
    }

    private static readonly TokenUsage InputOnly = new(1000, 0, 0, 0);

    private static ModelPricing Pricing(decimal input) =>
        new() { InputPerMTok = input, OutputPerMTok = 1m, CacheWritePerMTok = 1m, CacheReadPerMTok = 1m };

    private static InvoiceGuardOptions OptionsWith(Action<Dictionary<string, ModelPricing>> change)
    {
        var o = TestOptions.Valid();
        change(o.Pricing);
        return o;
    }

    private static GuardedModelCaller CallerWith(IModelClient c, IAuditLog log, InvoiceGuardOptions o) => new(c, log, o);

    public static TheoryData<string, InvoiceGuardOptions> CostErrorCases() => new()
    {
        { "empty pricing", OptionsWith(p => p.Clear()) },
        { "negative price for requested model", OptionsWith(p => p["test-model"] = Pricing(-3m)) },
        { "overflow", OptionsWith(p => p["test-model"] = Pricing(decimal.MaxValue)) },
    };

    [Theory]
    [MemberData(nameof(CostErrorCases))]
    public async Task CallAsync_CostEstimationFails_ReturnsCostUnknownWithResponseAndError(string name, InvoiceGuardOptions o)
    {
        _ = name;
        var run = new InvoiceRun("r", 1m);

        var result = await CallerWith(FakeModelClient.ReturningText("{\"a\":1}", usage: InputOnly), _audit, o)
            .CallAsync(run, "extractor", Request());

        Assert.Equal(CallStatus.CostUnknown, result.Status);
        Assert.Equal("{\"a\":1}", result.Response!.Text);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Theory]
    [MemberData(nameof(CostErrorCases))]
    public async Task CallAsync_CostEstimationFails_WritesOneAuditRowWithZeroCostAndCostErrorOutcome(string name, InvoiceGuardOptions o)
    {
        _ = name;
        await CallerWith(FakeModelClient.ReturningText("{}", usage: InputOnly), _audit, o)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        var row = Assert.Single(_audit.Entries);
        Assert.Equal(0m, row.EstimatedCostUsd);
        Assert.Equal("cost_error: end_turn", row.Outcome);
        Assert.Equal(1000, row.InputTokens);
    }

    [Theory]
    [MemberData(nameof(CostErrorCases))]
    public async Task CallAsync_CostEstimationFails_MarksRunCostUnknownWithoutSpend(string name, InvoiceGuardOptions o)
    {
        _ = name;
        var run = new InvoiceRun("r", 1m);

        await CallerWith(FakeModelClient.ReturningText("{}", usage: InputOnly), _audit, o)
            .CallAsync(run, "extractor", Request());

        Assert.True(run.IsCostUnknown);
        Assert.True(run.IsOverCap);
        Assert.Equal(0m, run.SpentUsd);
    }

    [Fact]
    public async Task CallAsync_NegativePriceOnServedModelOnly_ReturnsCostUnknown()
    {
        var o = OptionsWith(p => p["big-model"] = Pricing(-5m));
        var run = new InvoiceRun("r", 1m);

        var result = await CallerWith(FakeModelClient.ReturningText("{}", model: "big-model", usage: InputOnly), _audit, o)
            .CallAsync(run, "extractor", Request());

        Assert.Equal(CallStatus.CostUnknown, result.Status);
        var row = Assert.Single(_audit.Entries);
        Assert.Equal("test-model", row.RequestedModel);
        Assert.Equal("big-model", row.ServedModel);
        Assert.True(run.IsCostUnknown);
    }

    [Fact]
    public async Task CallAsync_NegativePriceOnRequestedModelOnlyButServedModelFine_Completes()
    {
        var o = OptionsWith(p => p["test-model"] = Pricing(-3m));

        var result = await CallerWith(FakeModelClient.ReturningText("{}", model: "big-model", usage: InputOnly), _audit, o)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.Completed, result.Status);
    }

    [Fact]
    public async Task CallAsync_UnknownServedModelAndHighestRateNegative_ReturnsCostUnknown()
    {
        var o = OptionsWith(p =>
        {
            p["test-model"] = Pricing(-3m);
            p["big-model"] = Pricing(-1m);
        });
        var run = new InvoiceRun("r", 1m);

        var result = await CallerWith(FakeModelClient.ReturningText("{}", model: "mystery", usage: InputOnly), _audit, o)
            .CallAsync(run, "extractor", Request());

        Assert.Equal(CallStatus.CostUnknown, result.Status);
        Assert.True(run.IsCostUnknown);
        Assert.Single(_audit.Entries);
    }

    [Theory]
    [InlineData("refusal")]
    [InlineData("max_tokens")]
    public async Task CallAsync_CostErrorWithRefusalOrTruncation_ReturnsCostUnknownAndAuditsStopReason(string stop)
    {
        var o = OptionsWith(p => p.Clear());

        var result = await CallerWith(FakeModelClient.ReturningText("{}", stop, usage: InputOnly), _audit, o)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.CostUnknown, result.Status);
        Assert.Equal($"cost_error: {stop}", Assert.Single(_audit.Entries).Outcome);
    }

    [Fact]
    public async Task CallAsync_AfterCostError_SkipsWithoutCallingClientOrAuditing()
    {
        var o = OptionsWith(p => p.Clear());
        var client = FakeModelClient.ReturningText("{}", usage: InputOnly);
        var caller = CallerWith(client, _audit, o);
        var run = new InvoiceRun("r", 1m);
        await caller.CallAsync(run, "extractor", Request());

        var second = await caller.CallAsync(run, "extractor", Request());

        Assert.Equal(CallStatus.SkippedCostCap, second.Status);
        Assert.Single(client.Requests);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task CallAsync_AfterCostError_ErrorSaysSpendUnknownNotCostCap()
    {
        var o = OptionsWith(p => p.Clear());
        var caller = CallerWith(FakeModelClient.ReturningText("{}", usage: InputOnly), _audit, o);
        var run = new InvoiceRun("r", 1m);
        await caller.CallAsync(run, "extractor", Request());

        var second = await caller.CallAsync(run, "extractor", Request());

        Assert.Contains("unknown", second.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Cost cap reached", second.Error);
    }

    [Fact]
    public async Task CallAsync_OverCapWithoutCostError_StillSaysCostCapReached()
    {
        var run = new InvoiceRun("r", 1m);
        run.AddCost(1m);

        var result = await Caller(FakeModelClient.ReturningText("{}")).CallAsync(run, "extractor", Request());

        Assert.Contains("Cost cap", result.Error);
    }

    [Fact]
    public async Task CallAsync_CostErrorAndAuditWriteBothFail_ReturnsAuditFailedMentioningBoth()
    {
        var log = new ThrowingAuditLog(new InvalidOperationException("db locked"));
        var run = new InvoiceRun("r", 1m);

        var result = await CallerWith(FakeModelClient.ReturningText("{}", usage: InputOnly), log, OptionsWith(p => p.Clear()))
            .CallAsync(run, "extractor", Request());

        Assert.Equal(CallStatus.AuditFailed, result.Status);
        Assert.NotNull(result.Response);
        Assert.Contains("db locked", result.Error);
        Assert.Contains("cost", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("No model pricing configured", result.Error);
        Assert.Equal(1, log.Attempts);
        Assert.True(run.IsCostUnknown);
    }

    [Fact]
    public async Task CallAsync_CostErrorMessage_NamesExceptionType()
    {
        var result = await CallerWith(FakeModelClient.ReturningText("{}", usage: InputOnly), _audit, OptionsWith(p => p.Clear()))
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Contains(nameof(InvalidOperationException), result.Error);
    }

    [Fact]
    public async Task CallAsync_ClientThrowsModelApiException_ErrorIsShortMessageWithoutTypeName()
    {
        var ex = new ModelApiException(ModelErrorKind.QuotaExhausted, "Daily quota used up.", "429 RESOURCE_EXHAUSTED: {raw}");

        var result = await Caller(FakeModelClient.Throwing(ex)).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.ApiError, result.Status);
        Assert.Equal("Daily quota used up.", result.Error);
    }

    [Fact]
    public async Task CallAsync_ClientThrowsModelApiException_AuditOutcomeHasKindAndDetail()
    {
        var ex = new ModelApiException(ModelErrorKind.Overloaded, "busy", "503 UNAVAILABLE: high demand");

        await Caller(FakeModelClient.Throwing(ex)).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal("api_error: Overloaded: 503 UNAVAILABLE: high demand", Assert.Single(_audit.Entries).Outcome);
    }

    [Fact]
    public async Task CallAsync_ModelApiExceptionDetailTooLong_AuditOutcomeCutsDetailTo1000PlusEllipsis()
    {
        var ex = new ModelApiException(ModelErrorKind.Other, "short", new string('d', 1500));

        await Caller(FakeModelClient.Throwing(ex)).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal("api_error: Other: " + new string('d', 1000) + "...", Assert.Single(_audit.Entries).Outcome);
    }

    [Fact]
    public async Task CallAsync_ModelApiExceptionDetailExactly1000_AuditOutcomeNotCut()
    {
        var ex = new ModelApiException(ModelErrorKind.Other, "short", new string('d', 1000));

        await Caller(FakeModelClient.Throwing(ex)).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal("api_error: Other: " + new string('d', 1000), Assert.Single(_audit.Entries).Outcome);
    }

    [Fact]
    public async Task CallAsync_GenericExceptionWithLongMessage_ErrorCutTo300PlusEllipsis()
    {
        var result = await Caller(FakeModelClient.Throwing(new HttpRequestException(new string('m', 400))))
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal("HttpRequestException: " + new string('m', 300) + "...", result.Error);
    }

    [Fact]
    public async Task CallAsync_GenericExceptionWithLongMessage_AuditOutcomeCutTo1000PlusEllipsis()
    {
        await Caller(FakeModelClient.Throwing(new HttpRequestException(new string('m', 1200))))
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal("api_error: HttpRequestException: " + new string('m', 1000) + "...", Assert.Single(_audit.Entries).Outcome);
    }

    [Fact]
    public async Task CallAsync_GenericExceptionWithShortMessage_AuditOutcomeHasTypeAndMessage()
    {
        await Caller(FakeModelClient.Throwing(new HttpRequestException("boom")))
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal("api_error: HttpRequestException: boom", Assert.Single(_audit.Entries).Outcome);
    }

    [Fact]
    public async Task CallAsync_Timeout_ErrorMentionsConfiguredRequestTimeout()
    {
        _options.RequestTimeoutSeconds = 45;

        var result = await Caller(FakeModelClient.Throwing(new OperationCanceledException()))
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Contains("timed out", result.Error);
        Assert.Contains("45", result.Error);
    }

    [Fact]
    public async Task CallAsync_Timeout_AuditOutcomeStartsWithApiErrorTimeout()
    {
        await Caller(FakeModelClient.Throwing(new TaskCanceledException()))
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.StartsWith("api_error: timeout", Assert.Single(_audit.Entries).Outcome);
    }

    [Fact]
    public async Task CallAsync_ModelApiExceptionAndAuditFails_ErrorKeepsShortMessageAndMentionsAudit()
    {
        var log = new ThrowingAuditLog(new InvalidOperationException("db locked"));
        var ex = new ModelApiException(ModelErrorKind.RateLimited, "Slow down.", "429");

        var result = await CallerWith(FakeModelClient.Throwing(ex), log)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.StartsWith("Slow down.", result.Error);
        Assert.Contains("db locked", result.Error);
    }
}
