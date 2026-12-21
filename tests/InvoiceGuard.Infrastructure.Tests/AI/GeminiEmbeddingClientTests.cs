using InvoiceGuard.Core.AI;
using InvoiceGuard.Infrastructure.AI;

namespace InvoiceGuard.Infrastructure.Tests.AI;

public class GeminiEmbeddingClientTests
{
    private static EmbeddingRequest Request(EmbeddingPurpose purpose = EmbeddingPurpose.Document, int dims = 768, params string[] texts) =>
        new("gemini-embedding-001", texts.Length == 0 ? ["a", "b"] : texts, purpose, dims);

    [Theory]
    [InlineData(EmbeddingPurpose.Document, "RETRIEVAL_DOCUMENT")]
    [InlineData(EmbeddingPurpose.Query, "RETRIEVAL_QUERY")]
    public void BuildConfig_Purpose_SetsTaskType(EmbeddingPurpose purpose, string expected) =>
        Assert.Equal(expected, GeminiEmbeddingClient.BuildConfig(Request(purpose)).TaskType);

    [Theory]
    [InlineData(256)]
    [InlineData(768)]
    public void BuildConfig_Dimensions_SetsOutputDimensionality(int dims) =>
        Assert.Equal(dims, GeminiEmbeddingClient.BuildConfig(Request(dims: dims)).OutputDimensionality);

    [Fact]
    public void BuildConfig_UnknownPurpose_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => GeminiEmbeddingClient.BuildConfig(Request((EmbeddingPurpose)99)));

    [Fact]
    public void BuildContents_ThreeTexts_GivesOneContentEachInOrder()
    {
        var contents = GeminiEmbeddingClient.BuildContents(Request(texts: ["one", "two", "three"]));

        Assert.Equal(["one", "two", "three"], contents.Select(c => Assert.Single(c.Parts!).Text));
    }

    [Fact]
    public void BuildContents_Text_IsNotModified()
    {
        var contents = GeminiEmbeddingClient.BuildContents(Request(texts: ["  spaced <tag> \n text "]));

        Assert.Equal("  spaced <tag> \n text ", contents[0].Parts![0].Text);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(4, 1)]
    [InlineData(5, 2)]
    [InlineData(8, 2)]
    [InlineData(9, 3)]
    public void EstimateTokens_OneText_RoundsCharsOverFourUp(int chars, long expected) =>
        Assert.Equal(expected, GeminiEmbeddingClient.EstimateTokens([new string('x', chars)]));

    [Fact]
    public void EstimateTokens_SeveralTexts_SumsEachRoundedUp() =>
        Assert.Equal(1 + 2 + 3, GeminiEmbeddingClient.EstimateTokens([new string('x', 3), new string('x', 5), new string('x', 12)]));

    [Fact]
    public void EstimateTokens_NoTexts_IsZero() =>
        Assert.Equal(0, GeminiEmbeddingClient.EstimateTokens([]));
}
