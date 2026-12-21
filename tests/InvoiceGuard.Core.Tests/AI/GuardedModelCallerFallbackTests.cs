using System.Text.Json;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Tests.Fixtures;

namespace InvoiceGuard.Core.Tests.AI;

public class GuardedModelCallerFallbackTests
{
    private static readonly DateTimeOffset Noon = new(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryAuditLog _audit = new();
    private readonly InvoiceGuardOptions _options = TestOptions.Valid();
    private readonly MutableTimeProvider _clock = new(Noon);

    private static ModelRequest Request() => new(
        "test-model", "sys", [], "hi", JsonDocument.Parse("{}").RootElement, 100, "low");

    private static ModelApiException Api(ModelErrorKind kind, TimeSpan? retryAfter = null) =>
        new(kind, $"{kind} message.", $"{kind} detail", retryAfter);

    private static FakeModelClient FallbackClient(string text = "{\"from\":\"fallback\"}") =>
        FakeModelClient.ReturningText(text, model: "big-model");

    private GuardedModelCaller Caller(IModelClient main, IModelClient? fallback) => new(main, _audit, _options, _clock,
        fallback is null ? null : new ModelFallback(fallback, "big-model"));

    [Theory]
    [InlineData(ModelErrorKind.QuotaExhausted)]
    [InlineData(ModelErrorKind.RateLimited)]
    [InlineData(ModelErrorKind.Overloaded)]
    public async Task CallAsync_MainFailsWithFallbackWorthyError_UsesFallbackModelAndClient(ModelErrorKind kind)
    {
        var main = FakeModelClient.Throwing(Api(kind));
        var fallback = FallbackClient();

        var r = await Caller(main, fallback).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.Completed, r.Status);
        Assert.Equal("test-model", Assert.Single(main.Requests).Model);
        Assert.Equal("big-model", Assert.Single(fallback.Requests).Model);
        Assert.Equal("{\"from\":\"fallback\"}", r.Response!.Text);
    }

    [Fact]
    public async Task CallAsync_FallbackUsed_SendsSameRequestExceptModel()
    {
        var main = FakeModelClient.Throwing(Api(ModelErrorKind.RateLimited));
        var fallback = FallbackClient();
        var request = Request();

        await Caller(main, fallback).CallAsync(new InvoiceRun("r", 1m), "extractor", request);

        Assert.Equal(request with { Model = "big-model" }, fallback.Requests[0]);
    }

    [Fact]
    public async Task CallAsync_FallbackUsed_AuditsFailedMainCallAndFallbackCall()
    {
        var main = FakeModelClient.Throwing(Api(ModelErrorKind.Overloaded));

        await Caller(main, FallbackClient()).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(2, _audit.Entries.Count);
        Assert.Equal("test-model", _audit.Entries[0].RequestedModel);
        Assert.StartsWith("api_error: Overloaded", _audit.Entries[0].Outcome);
        Assert.Equal("big-model", _audit.Entries[1].RequestedModel);
        Assert.Equal("end_turn", _audit.Entries[1].Outcome);
        Assert.All(_audit.Entries, e => Assert.Equal("extractor", e.Agent));
    }

    [Fact]
    public async Task CallAsync_FallbackUsed_AddsOnlyFallbackCostToRun()
    {
        var run = new InvoiceRun("r", 100m);

        await Caller(FakeModelClient.Throwing(Api(ModelErrorKind.RateLimited)), FallbackClient())
            .CallAsync(run, "extractor", Request());

        Assert.Equal(_audit.Entries[1].EstimatedCostUsd, run.SpentUsd);
        Assert.True(run.SpentUsd > 0);
    }

    [Theory]
    [InlineData(ModelErrorKind.BadRequest)]
    [InlineData(ModelErrorKind.Unauthorized)]
    [InlineData(ModelErrorKind.Other)]
    public async Task CallAsync_MainFailsWithOtherApiError_DoesNotFallBack(ModelErrorKind kind)
    {
        var fallback = FallbackClient();

        var r = await Caller(FakeModelClient.Throwing(Api(kind)), fallback)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.ApiError, r.Status);
        Assert.Empty(fallback.Requests);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task CallAsync_MainTimesOut_DoesNotFallBack()
    {
        var fallback = FallbackClient();

        var r = await Caller(FakeModelClient.Throwing(new TaskCanceledException("slow")), fallback)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.ApiError, r.Status);
        Assert.Empty(fallback.Requests);
    }

    [Fact]
    public async Task CallAsync_MainThrowsNonModelApiException_DoesNotFallBack()
    {
        var fallback = FallbackClient();

        var r = await Caller(FakeModelClient.Throwing(new InvalidOperationException("sdk bug")), fallback)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.ApiError, r.Status);
        Assert.Empty(fallback.Requests);
    }

    [Fact]
    public async Task CallAsync_CallerCancels_DoesNotFallBack()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var fallback = FallbackClient();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Caller(FakeModelClient.Throwing(new OperationCanceledException(cts.Token)), fallback)
                .CallAsync(new InvoiceRun("r", 1m), "extractor", Request(), cts.Token));

        Assert.Empty(fallback.Requests);
    }

    [Fact]
    public async Task CallAsync_NoFallbackConfigured_ReturnsMainApiError()
    {
        var r = await Caller(FakeModelClient.Throwing(Api(ModelErrorKind.QuotaExhausted)), null)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.ApiError, r.Status);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task CallAsync_MainRefuses_DoesNotFallBack()
    {
        var fallback = FallbackClient();

        var r = await Caller(FakeModelClient.ReturningText("{}", "refusal"), fallback)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.Refused, r.Status);
        Assert.Empty(fallback.Requests);
    }

    [Fact]
    public async Task CallAsync_BothFail_ReturnsApiErrorWithBothMessages()
    {
        var main = FakeModelClient.Throwing(new ModelApiException(ModelErrorKind.QuotaExhausted, "Main is out of quota.", "d"));
        var fallback = FakeModelClient.Throwing(new ModelApiException(ModelErrorKind.Other, "Fallback is down.", "d"));

        var r = await Caller(main, fallback).CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.ApiError, r.Status);
        Assert.Contains("Main is out of quota.", r.Error);
        Assert.Contains("Fallback is down.", r.Error);
        Assert.Equal(2, _audit.Entries.Count);
    }

    [Fact]
    public async Task CallAsync_FallbackRefuses_ReturnsRefusedFromFallback()
    {
        var refusing = FakeModelClient.ReturningText("{}", "refusal", model: "big-model");
        var r = await Caller(FakeModelClient.Throwing(Api(ModelErrorKind.RateLimited)), refusing)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());
        Assert.Equal(CallStatus.Refused, r.Status);
    }

    [Fact]
    public async Task CallAsync_MainFailsAndDailyLimitReachedBeforeFallback_SkipsFallback()
    {
        // The failed main call is audited, which uses up the single allowed call of the day.
        _options.MaxDailyModelCalls = 1;
        var fallback = FallbackClient();

        var r = await Caller(FakeModelClient.Throwing(Api(ModelErrorKind.RateLimited)), fallback)
            .CallAsync(new InvoiceRun("r", 1m), "extractor", Request());

        Assert.Equal(CallStatus.ApiError, r.Status);
        Assert.Empty(fallback.Requests);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task CallAsync_QuotaExhaustedWithRetryAfter_LaterCallsSkipMainUntilTimePasses()
    {
        var main = FakeModelClient.Throwing(Api(ModelErrorKind.QuotaExhausted, TimeSpan.FromHours(2)));
        var fallback = FallbackClient();
        var caller = Caller(main, fallback);

        await caller.CallAsync(new InvoiceRun("a", 1m), "extractor", Request());
        _clock.Advance(TimeSpan.FromMinutes(30));
        var second = await caller.CallAsync(new InvoiceRun("b", 1m), "extractor", Request());

        Assert.Equal(CallStatus.Completed, second.Status);
        Assert.Single(main.Requests);
        Assert.Equal(2, fallback.Requests.Count);
        Assert.Equal("big-model", _audit.Entries[^1].RequestedModel);
    }

    [Fact]
    public async Task CallAsync_RetryAfterHasPassed_MainIsTriedAgain()
    {
        var main = FakeModelClient.Throwing(Api(ModelErrorKind.QuotaExhausted, TimeSpan.FromHours(1)));
        var fallback = FallbackClient();
        var caller = Caller(main, fallback);

        await caller.CallAsync(new InvoiceRun("a", 1m), "extractor", Request());
        _clock.Advance(TimeSpan.FromHours(1).Add(TimeSpan.FromSeconds(1)));
        await caller.CallAsync(new InvoiceRun("b", 1m), "extractor", Request());

        Assert.Equal(2, main.Requests.Count);
    }

    [Fact]
    public async Task CallAsync_QuotaExhaustedWithoutRetryAfter_NextCallTriesMainAgain()
    {
        var main = FakeModelClient.Throwing(Api(ModelErrorKind.QuotaExhausted));
        var caller = Caller(main, FallbackClient());

        await caller.CallAsync(new InvoiceRun("a", 1m), "extractor", Request());
        await caller.CallAsync(new InvoiceRun("b", 1m), "extractor", Request());

        Assert.Equal(2, main.Requests.Count);
    }

    [Fact]
    public async Task CallAsync_RateLimitedWithRetryAfter_NextCallTriesMainAgain()
    {
        var main = FakeModelClient.Throwing(Api(ModelErrorKind.RateLimited, TimeSpan.FromHours(1)));
        var caller = Caller(main, FallbackClient());

        await caller.CallAsync(new InvoiceRun("a", 1m), "extractor", Request());
        await caller.CallAsync(new InvoiceRun("b", 1m), "extractor", Request());

        Assert.Equal(2, main.Requests.Count);
    }

    [Fact]
    public async Task CallAsync_MainBlockedAndDailyLimitReached_SkipsAndCallsNoModel()
    {
        var main = FakeModelClient.Throwing(Api(ModelErrorKind.QuotaExhausted, TimeSpan.FromHours(2)));
        var fallback = FallbackClient();
        var caller = Caller(main, fallback);
        await caller.CallAsync(new InvoiceRun("a", 1m), "extractor", Request());
        _options.MaxDailyModelCalls = 2;

        var r = await caller.CallAsync(new InvoiceRun("b", 1m), "extractor", Request());

        Assert.Equal(CallStatus.SkippedDailyLimit, r.Status);
        Assert.Single(fallback.Requests);
    }

    [Fact]
    public async Task CallStructuredAsync_RetryAfterFallback_AuditsRetryAgentWithFallbackModel()
    {
        var main = FakeModelClient.Throwing(Api(ModelErrorKind.RateLimited));
        var i = 0;
        var fallback = new FakeModelClient(_ => new ModelResponse("big-model", i++ == 0 ? "bad" : "good", "end_turn",
            new TokenUsage(10, 10, 0, 0), 1));

        var r = await Caller(main, fallback).CallStructuredAsync(new InvoiceRun("r", 1m), "extractor", Request(),
            t => t == "good" ? "ok" : throw new JsonException("bad"));

        Assert.Equal("ok", r.Value);
        var last = _audit.Entries[^1];
        Assert.Equal("extractor-retry", last.Agent);
        Assert.Equal("big-model", last.RequestedModel);
    }
}
