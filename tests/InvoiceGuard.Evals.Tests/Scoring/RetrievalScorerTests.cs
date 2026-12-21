using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Evals.Scoring;

namespace InvoiceGuard.Evals.Tests.Scoring;

public class RetrievalScorerTests
{
    private static Clause Clause(string document, string section, int part = 1) => new(
        $"{document}#{section}{(part > 1 ? $"-{part}" : "")}", document, "Title", KnowledgeKind.Contract, "V-1",
        null, null, section, "text");

    private static RetrievalQuery Query(params CitedSection[] relevant) =>
        new("q", "query", "V-1", null, relevant);

    [Fact]
    public void Score_RelevantSectionFirst_ReciprocalRankIsOne()
    {
        var score = RetrievalScorer.Score(Query(new CitedSection("a", "1")), "mode", [Clause("a", "1"), Clause("b", "1")]);

        Assert.Equal(1.0, score.ReciprocalRank);
        Assert.Equal(1.0, score.RecallAtK[1]);
    }

    [Fact]
    public void Score_RelevantSectionThird_ReciprocalRankIsOneThird()
    {
        var score = RetrievalScorer.Score(Query(new CitedSection("c", "1")), "mode",
            [Clause("a", "1"), Clause("b", "1"), Clause("c", "1")]);

        Assert.Equal(1.0 / 3, score.ReciprocalRank, 10);
        Assert.Equal(0.0, score.RecallAtK[1]);
        Assert.Equal(1.0, score.RecallAtK[3]);
    }

    [Fact]
    public void Score_NoRelevantSection_ScoresZero()
    {
        var score = RetrievalScorer.Score(Query(new CitedSection("z", "1")), "mode", [Clause("a", "1")]);

        Assert.Equal(0.0, score.ReciprocalRank);
        Assert.All(RetrievalScorer.Ks, k => Assert.Equal(0.0, score.RecallAtK[k]));
    }

    [Fact]
    public void Score_TwoRelevantSectionsOneFound_RecallIsHalf()
    {
        var score = RetrievalScorer.Score(Query(new CitedSection("a", "1"), new("b", "2")), "mode", [Clause("a", "1"), Clause("x", "1")]);

        Assert.Equal(0.5, score.RecallAtK[5]);
    }

    [Fact]
    public void Score_SectionSplitIntoParts_CountsOnceAtBestRank()
    {
        // The second part of section a/1 must not push the relevant b/1 out of the top 2.
        var score = RetrievalScorer.Score(Query(new CitedSection("b", "1")), "mode",
            [Clause("a", "1"), Clause("a", "1", part: 2), Clause("b", "1")]);

        Assert.Equal(0.5, score.ReciprocalRank);
        Assert.Equal([new("a", "1"), new CitedSection("b", "1")], score.Retrieved);
    }

    [Fact]
    public void Failed_ScoresZeroAndKeepsTheError()
    {
        var score = RetrievalScorer.Failed(Query(new CitedSection("a", "1")), "mode", "overloaded");

        Assert.Equal(0.0, score.ReciprocalRank);
        Assert.Equal("overloaded", score.Error);
        Assert.Empty(score.Retrieved);
    }

    [Fact]
    public void Summarise_AveragesAndCountsFailures()
    {
        var hit = RetrievalScorer.Score(Query(new CitedSection("a", "1")), "m", [Clause("a", "1")]);
        var failed = RetrievalScorer.Failed(Query(new CitedSection("a", "1")), "m", "x");

        var summary = RetrievalScorer.Summarise("m", [hit, failed]);

        Assert.Equal(2, summary.Queries);
        Assert.Equal(0.5, summary.MeanReciprocalRank);
        Assert.Equal(0.5, summary.MeanRecallAtK[1]);
        Assert.Equal(1, summary.Failed);
    }

    [Fact]
    public void Summarise_NoScores_IsZero()
    {
        var summary = RetrievalScorer.Summarise("m", []);

        Assert.Equal(0, summary.Queries);
        Assert.Equal(0.0, summary.MeanReciprocalRank);
    }

    [Fact]
    public void CitedSection_Matches_ComparesDocumentAndSectionOrdinally()
    {
        var section = new CitedSection("a", "1. Prices");

        Assert.True(section.Matches(Clause("a", "1. Prices")));
        Assert.False(section.Matches(Clause("a", "1. prices")));
        Assert.False(section.Matches(Clause("b", "1. Prices")));
    }
}
