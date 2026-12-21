using System.Text.Json;
using Google.GenAI.Types;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Domain;
using InvoiceGuard.Infrastructure.AI;

namespace InvoiceGuard.Infrastructure.Tests.AI;

public class GeminiModelClientTests
{
    private const string Schema = """{"type":"object","additionalProperties":false}""";

    public static TheoryData<string, ThinkingLevel> EffortLevels => new()
    {
        { "low", ThinkingLevel.Low },
        { "medium", ThinkingLevel.Medium },
        { "high", ThinkingLevel.High },
        { "xhigh", ThinkingLevel.High },
        { "max", ThinkingLevel.High },
    };

    public static TheoryData<FinishReason?> NonStopFinishReasons => new()
    {
        FinishReason.Safety,
        FinishReason.Recitation,
        FinishReason.Other,
        FinishReason.Blocklist,
        FinishReason.ProhibitedContent,
        FinishReason.Spii,
        FinishReason.MalformedFunctionCall,
        (FinishReason?)null,
    };

    private static ModelRequest Request(IReadOnlyList<InvoiceDocument>? docs = null, string effort = "medium")
    {
        using var schema = JsonDocument.Parse(Schema);
        return new ModelRequest("req-model", "system text", docs ?? [], "user text", schema.RootElement.Clone(), 1234, effort);
    }

    private static GenerateContentResponse Response(
        FinishReason? finish, string text = "{}", string? modelVersion = "served-model") => new()
        {
            ModelVersion = modelVersion,
            Candidates = [new Candidate { FinishReason = finish, Content = new Content { Parts = [new Part { Text = text }] } }],
        };

    [Fact]
    public void RetryOptions_Always_AllowsFourAttemptsInTotal()
    {
        Assert.Equal(4, GeminiModelClient.RetryOptions.Attempts);
    }

    [Fact]
    public void RetryOptions_Always_UsesExponentialBackoffSettings()
    {
        var options = GeminiModelClient.RetryOptions;
        Assert.Equal(2.0, options.InitialDelay);
        Assert.Equal(30.0, options.MaxDelay);
        Assert.Equal(2.0, options.ExpBase);
        Assert.Equal(1.0, options.Jitter);
    }

    [Fact]
    public void RetryOptions_Always_RetriesExactlyTransientStatusCodes()
    {
        var codes = GeminiModelClient.RetryOptions.HttpStatusCodes!.Select(c => (int)c).Order().ToArray();
        // 429 is not retried: Gemini uses it for a used-up daily quota, where retrying only burns time.
        Assert.Equal([408, 500, 502, 503, 504], codes);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(429)]
    public void RetryOptions_ClientError_IsNotRetried(int status)
    {
        Assert.DoesNotContain(GeminiModelClient.RetryOptions.HttpStatusCodes!.Select(c => (int)c), c => c == status);
    }

    [Fact]
    public void RetryOptions_Always_BackoffDelaysStayUnderMaxDelay()
    {
        var options = GeminiModelClient.RetryOptions;
        double[] expected = [2, 4, 8];
        for (var retry = 0; retry < options.Attempts - 1; retry++)
        {
            var delay = (double)options.InitialDelay! * Math.Pow((double)options.ExpBase!, retry);
            Assert.Equal(expected[retry], delay);
            Assert.True(delay + (double)options.Jitter! <= options.MaxDelay);
        }
    }

    [Fact]
    public void RetryOptions_AccessedTwice_ReturnsIndependentInstances()
    {
        var first = GeminiModelClient.RetryOptions;
        first.Attempts = 1;
        first.HttpStatusCodes!.Add(400);

        var second = GeminiModelClient.RetryOptions;
        Assert.NotSame(first, second);
        Assert.Equal(4, second.Attempts);
        Assert.DoesNotContain(400, second.HttpStatusCodes!.Select(c => (int)c));
    }

    [Fact]
    public void BuildContent_WithDocuments_PutsDocumentsInOrderThenText()
    {
        var docs = new[]
        {
            new InvoiceDocument("a.pdf", "application/pdf", [1, 2]),
            new InvoiceDocument("b.png", "image/png", [3]),
        };
        var content = GeminiModelClient.BuildContent(Request(docs));

        Assert.Equal("user", content.Role);
        Assert.Equal(3, content.Parts!.Count);
        Assert.Equal([1, 2], content.Parts[0].InlineData!.Data);
        Assert.Equal("application/pdf", content.Parts[0].InlineData!.MimeType);
        Assert.Equal([3], content.Parts[1].InlineData!.Data);
        Assert.Equal("image/png", content.Parts[1].InlineData!.MimeType);
        Assert.Equal("user text", content.Parts[2].Text);
    }

    [Fact]
    public void BuildContent_NoDocuments_HasOnlyTextPart()
    {
        var content = GeminiModelClient.BuildContent(Request());
        var part = Assert.Single(content.Parts!);
        Assert.Equal("user text", part.Text);
    }

    [Fact]
    public void BuildConfig_Always_SetsSystemPromptAndLimits()
    {
        var config = GeminiModelClient.BuildConfig(Request());
        Assert.Equal("system text", Assert.Single(config.SystemInstruction!.Parts!).Text);
        Assert.Equal(1234, config.MaxOutputTokens);
        Assert.Equal("application/json", config.ResponseMimeType);
    }

    [Fact]
    public void BuildConfig_Always_SerializesOutputSchema()
    {
        var config = GeminiModelClient.BuildConfig(Request());
        Assert.Contains("additionalProperties", JsonSerializer.Serialize(config));
    }

    [Theory]
    [MemberData(nameof(EffortLevels))]
    public void BuildConfig_Effort_MapsToThinkingLevel(string effort, ThinkingLevel expected)
    {
        var config = GeminiModelClient.BuildConfig(Request(effort: effort));
        Assert.Equal(expected, config.ThinkingConfig!.ThinkingLevel);
    }

    [Theory]
    [InlineData("")]
    [InlineData("HIGH")]
    [InlineData("extreme")]
    public void ToThinkingLevel_UnknownEffort_Throws(string effort)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => GeminiModelClient.ToThinkingLevel(effort));
    }

    [Fact]
    public void ToModelResponse_ModelVersionSet_UsesServedModel()
    {
        var r = GeminiModelClient.ToModelResponse(Request(), Response(FinishReason.Stop), 5);
        Assert.Equal("served-model", r.Model);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void ToModelResponse_ModelVersionBlank_FallsBackToRequestModel(string? version)
    {
        var r = GeminiModelClient.ToModelResponse(Request(), Response(FinishReason.Stop, modelVersion: version), 5);
        Assert.Equal("req-model", r.Model);
    }

    [Fact]
    public void ToModelResponse_Always_PassesLatencyThrough()
    {
        Assert.Equal(77, GeminiModelClient.ToModelResponse(Request(), Response(FinishReason.Stop), 77).LatencyMs);
    }

    [Fact]
    public void ToModelResponse_ThoughtAndNullParts_AreSkippedFromText()
    {
        var response = new GenerateContentResponse
        {
            Candidates =
            [
                new Candidate
                {
                    FinishReason = FinishReason.Stop,
                    Content = new Content
                    {
                        Parts =
                        [
                            new Part { Text = "thinking", Thought = true },
                            new Part { Text = "{\"a\":" },
                            new Part { Text = null },
                            new Part { Text = "1}" },
                        ],
                    },
                },
            ],
        };
        Assert.Equal("{\"a\":1}", GeminiModelClient.ToModelResponse(Request(), response, 1).Text);
    }

    [Fact]
    public void ToModelResponse_OnlyThoughtParts_TextIsNull()
    {
        var response = new GenerateContentResponse
        {
            Candidates =
            [
                new Candidate
                {
                    FinishReason = FinishReason.Stop,
                    Content = new Content { Parts = [new Part { Text = "hmm", Thought = true }] },
                },
            ],
        };
        Assert.Null(GeminiModelClient.ToModelResponse(Request(), response, 1).Text);
    }

    [Fact]
    public void ToModelResponse_NullCandidates_RefusalWithNullText()
    {
        var r = GeminiModelClient.ToModelResponse(Request(), new GenerateContentResponse { Candidates = null }, 1);
        Assert.Equal("refusal", r.StopReason);
        Assert.Null(r.Text);
    }

    [Fact]
    public void ToModelResponse_EmptyCandidates_Refusal()
    {
        var r = GeminiModelClient.ToModelResponse(Request(), new GenerateContentResponse { Candidates = [] }, 1);
        Assert.Equal("refusal", r.StopReason);
    }

    [Fact]
    public void ToModelResponse_PromptBlocked_RefusalEvenWithStopCandidate()
    {
        var response = Response(FinishReason.Stop);
        response.PromptFeedback = new GenerateContentResponsePromptFeedback { BlockReason = BlockedReason.Safety };
        Assert.Equal("refusal", GeminiModelClient.ToModelResponse(Request(), response, 1).StopReason);
    }

    [Fact]
    public void ToModelResponse_FinishStop_EndTurn()
    {
        Assert.Equal("end_turn", GeminiModelClient.ToModelResponse(Request(), Response(FinishReason.Stop), 1).StopReason);
    }

    [Fact]
    public void ToModelResponse_FinishMaxTokens_MaxTokens()
    {
        Assert.Equal("max_tokens", GeminiModelClient.ToModelResponse(Request(), Response(FinishReason.MaxTokens), 1).StopReason);
    }

    [Theory]
    [MemberData(nameof(NonStopFinishReasons))]
    public void ToModelResponse_OtherFinishReason_FailsClosedAsRefusal(FinishReason? finish)
    {
        Assert.Equal("refusal", GeminiModelClient.ToModelResponse(Request(), Response(finish), 1).StopReason);
    }

    [Fact]
    public void ToModelResponse_Usage_MapsCountsAndSubtractsCachedFromInput()
    {
        var response = Response(FinishReason.Stop);
        response.UsageMetadata = new GenerateContentResponseUsageMetadata
        {
            PromptTokenCount = 1000,
            CachedContentTokenCount = 400,
            CandidatesTokenCount = 50,
            ThoughtsTokenCount = 30,
        };
        var usage = GeminiModelClient.ToModelResponse(Request(), response, 1).Usage;
        Assert.Equal(new TokenUsage(600, 80, 0, 400), usage);
    }

    [Fact]
    public void ToModelResponse_CachedExceedsPrompt_InputClampedToZero()
    {
        var response = Response(FinishReason.Stop);
        response.UsageMetadata = new GenerateContentResponseUsageMetadata { PromptTokenCount = 10, CachedContentTokenCount = 25 };
        Assert.Equal(0, GeminiModelClient.ToModelResponse(Request(), response, 1).Usage.InputTokens);
    }

    [Fact]
    public void ToModelResponse_NoUsageMetadata_AllZero()
    {
        var usage = GeminiModelClient.ToModelResponse(Request(), Response(FinishReason.Stop), 1).Usage;
        Assert.Equal(new TokenUsage(0, 0, 0, 0), usage);
    }

    [Fact]
    public void ToModelResponse_MissingCounts_TreatedAsZero()
    {
        var response = Response(FinishReason.Stop);
        response.UsageMetadata = new GenerateContentResponseUsageMetadata { PromptTokenCount = 7 };
        Assert.Equal(new TokenUsage(7, 0, 0, 0), GeminiModelClient.ToModelResponse(Request(), response, 1).Usage);
    }

    private const string QuotaMessage =
        "You exceeded your current quota, please check your plan and billing details. * Quota exceeded for metric: " +
        "generativelanguage.googleapis.com/generate_content_free_tier_requests, limit: 20, model: gemini-3.8-flash, " +
        "description: Generate content requests per day limit exceeded on Free Tier. Please retry in 19h57m49.218634632s. " +
        "Details: {\"retryDelay\":\"71869s\"}";

    [Fact]
    public void ToModelApiException_DailyQuota429_IsQuotaExhaustedWithAdvice()
    {
        var ex = GeminiModelClient.ToModelApiException(429, "RESOURCE_EXHAUSTED", QuotaMessage, null);

        Assert.Equal(ModelErrorKind.QuotaExhausted, ex.Kind);
        Assert.Contains("daily quota", ex.Message);
        Assert.Contains("Try again in about 20 hours", ex.Message);
        Assert.Contains("invoiceguard.json", ex.Message);
        Assert.Equal(TimeSpan.FromSeconds(71869), ex.RetryAfter);
    }

    [Fact]
    public void ToModelApiException_DailyQuotaByPerDayMetricName_IsQuotaExhausted()
    {
        var ex = GeminiModelClient.ToModelApiException(429, null, "Quota exceeded for GenerateRequestsPerDayPerProjectPerModel", null);

        Assert.Equal(ModelErrorKind.QuotaExhausted, ex.Kind);
    }

    [Fact]
    public void ToModelApiException_DailyQuotaWithoutRetryDelay_DoesNotPromiseAWait()
    {
        var ex = GeminiModelClient.ToModelApiException(429, "RESOURCE_EXHAUSTED", "Quota exceeded, requests per day", null);

        Assert.Equal(ModelErrorKind.QuotaExhausted, ex.Kind);
        Assert.DoesNotContain("about", ex.Message);
        Assert.Null(ex.RetryAfter);
    }

    [Fact]
    public void ToModelApiException_QuotaPerMinute429_IsRateLimited()
    {
        var ex = GeminiModelClient.ToModelApiException(429, "RESOURCE_EXHAUSTED", "Quota exceeded: requests per minute. Please retry in 30s.", null);

        Assert.Equal(ModelErrorKind.RateLimited, ex.Kind);
        Assert.Contains("30 seconds", ex.Message);
    }

    [Fact]
    public void ToModelApiException_QuotaByMessageWithoutStatus_IsRateLimited()
    {
        Assert.Equal(ModelErrorKind.RateLimited,
            GeminiModelClient.ToModelApiException(429, null, "quota hit per minute", null).Kind);
    }

    [Fact]
    public void ToModelApiException_429WithoutQuota_IsRateLimited()
    {
        var ex = GeminiModelClient.ToModelApiException(429, "TOO_MANY", "slow down", null);

        Assert.Equal(ModelErrorKind.RateLimited, ex.Kind);
        Assert.Contains("Too many requests", ex.Message);
    }

    [Fact]
    public void ToModelApiException_429WithoutQuotaButPerDayText_IsNotQuotaExhausted()
    {
        Assert.Equal(ModelErrorKind.RateLimited,
            GeminiModelClient.ToModelApiException(429, null, "limit per day", null).Kind);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public void ToModelApiException_AuthFailure_IsUnauthorizedMentioningKeyVariable(int code)
    {
        var ex = GeminiModelClient.ToModelApiException(code, "PERMISSION_DENIED", "API key not valid", null);

        Assert.Equal(ModelErrorKind.Unauthorized, ex.Kind);
        Assert.Contains("GEMINI_API_KEY", ex.Message);
    }

    [Fact]
    public void ToModelApiException_404_IsBadRequestMentioningModel()
    {
        var ex = GeminiModelClient.ToModelApiException(404, "NOT_FOUND", "models/x is not found", null);

        Assert.Equal(ModelErrorKind.BadRequest, ex.Kind);
        Assert.Contains("Model", ex.Message);
    }

    [Fact]
    public void ToModelApiException_Other4xx_IsBadRequestWithCode()
    {
        var ex = GeminiModelClient.ToModelApiException(400, "INVALID_ARGUMENT", "bad", null);

        Assert.Equal(ModelErrorKind.BadRequest, ex.Kind);
        Assert.Contains("400", ex.Message);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(504)]
    public void ToModelApiException_5xx_IsOverloaded(int code)
    {
        Assert.Equal(ModelErrorKind.Overloaded, GeminiModelClient.ToModelApiException(code, "UNAVAILABLE", "high demand", null).Kind);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(302)]
    public void ToModelApiException_NonErrorStatus_IsOther(int code)
    {
        Assert.Equal(ModelErrorKind.Other, GeminiModelClient.ToModelApiException(code, null, "weird", null).Kind);
    }

    [Fact]
    public void ToModelApiException_Always_DetailIsRawStatusAndMessage()
    {
        var ex = GeminiModelClient.ToModelApiException(503, "UNAVAILABLE", "high demand", null);

        Assert.Equal("503 UNAVAILABLE: high demand", ex.Detail);
    }

    [Fact]
    public void ToModelApiException_InnerGiven_IsKept()
    {
        var inner = new InvalidOperationException("x");

        Assert.Same(inner, GeminiModelClient.ToModelApiException(500, null, "m", inner).InnerException);
    }

    [Theory]
    [InlineData(429, "RESOURCE_EXHAUSTED")]
    [InlineData(503, "UNAVAILABLE")]
    [InlineData(401, "UNAUTHENTICATED")]
    [InlineData(404, "NOT_FOUND")]
    public void ToModelApiException_RawJsonAndUrlInMessage_NeverLeaksIntoShortMessage(int code, string status)
    {
        var raw = "{\"error\":{\"details\":[{\"retryDelay\":\"71869s\"}]}} see https://ai.google.dev/gemini-api/docs/rate-limits";

        var ex = GeminiModelClient.ToModelApiException(code, status, raw, null);

        Assert.DoesNotContain("{", ex.Message);
        Assert.DoesNotContain("http", ex.Message);
    }

    [Fact]
    public void ParseRetryAfter_JsonAndTextBothPresent_PrefersJsonDetail()
    {
        Assert.Equal(TimeSpan.FromSeconds(71869), GeminiModelClient.ParseRetryAfter(QuotaMessage));
    }

    [Fact]
    public void ParseRetryAfter_JsonDecimalSeconds_Parsed()
    {
        Assert.Equal(TimeSpan.FromSeconds(0.5), GeminiModelClient.ParseRetryAfter("{\"retryDelay\": \"0.5s\"}"));
    }

    [Fact]
    public void ParseRetryAfter_TextHoursMinutesSeconds_Parsed()
    {
        var parsed = GeminiModelClient.ParseRetryAfter("Please retry in 19h57m49.218634632s.");

        Assert.Equal(19 * 3600 + 57 * 60 + 49.218634632, parsed!.Value.TotalSeconds, 3);
    }

    [Theory]
    [InlineData("Please retry in 30s.", 30)]
    [InlineData("Please retry in 2m.", 120)]
    [InlineData("Please retry in 2m10s.", 130)]
    [InlineData("Please retry in 1h.", 3600)]
    [InlineData("PLEASE RETRY IN 5S", 5)]
    public void ParseRetryAfter_PartsOptionalAndCaseInsensitive_Parsed(string message, double seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), GeminiModelClient.ParseRetryAfter(message));
    }

    [Theory]
    [InlineData("")]
    [InlineData("retry in later")]
    [InlineData("no hint here")]
    public void ParseRetryAfter_NoDelay_ReturnsNull(string message)
    {
        Assert.Null(GeminiModelClient.ParseRetryAfter(message));
    }

    [Theory]
    [InlineData(71869, "20 hours")]
    [InlineData(5400, "2 hours")]
    [InlineData(5399, "90 minutes")]
    [InlineData(90, "2 minutes")]
    [InlineData(89, "89 seconds")]
    [InlineData(30, "30 seconds")]
    [InlineData(0.2, "1 seconds")]
    [InlineData(0, "1 seconds")]
    public void Describe_Delay_RoundsUpInLargestFittingUnit(double seconds, string expected)
    {
        Assert.Equal(expected, GeminiModelClient.Describe(TimeSpan.FromSeconds(seconds)));
    }
}
