using System.Text.Json;
using Google.GenAI.Types;
using InvoiceGuard.Core.AI;

namespace InvoiceGuard.Core.Tests.AI;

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
        Assert.Equal([408, 429, 500, 502, 503, 504], codes);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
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
}
