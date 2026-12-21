using InvoiceGuard.Core.Retrieval;

namespace InvoiceGuard.Core.Tests.Retrieval;

public class ReciprocalRankFusionTests
{
    private static Clause C(string id) => new(id, "d", "T", KnowledgeKind.Policy, null, null, null, "S", "text " + id);

    private static IReadOnlyList<ScoredClause> List(params string[] ids) =>
        [.. ids.Select((id, i) => new ScoredClause(C(id), 100 - i))];

    [Fact]
    public void Fuse_NoLists_ReturnsEmpty() =>
        Assert.Empty(ReciprocalRankFusion.Fuse([]));

    [Fact]
    public void Fuse_EmptyLists_ReturnsEmpty() =>
        Assert.Empty(ReciprocalRankFusion.Fuse([List(), List()]));

    [Fact]
    public void Fuse_SingleList_ScoresOneOverKPlusRankFromOne()
    {
        var fused = ReciprocalRankFusion.Fuse([List("a", "b")], k: 60);

        Assert.Equal(["a", "b"], fused.Select(s => s.Clause.ClauseId));
        Assert.Equal(1.0 / 61, fused[0].Score, 12);
        Assert.Equal(1.0 / 62, fused[1].Score, 12);
    }

    [Fact]
    public void Fuse_ClauseInTwoLists_SumsScoresAndRanksHigher()
    {
        var fused = ReciprocalRankFusion.Fuse([List("a", "b"), List("c", "b")], k: 60);

        Assert.Equal("b", fused[0].Clause.ClauseId);
        Assert.Equal(1.0 / 62 + 1.0 / 62, fused[0].Score, 12);
    }

    [Fact]
    public void Fuse_DuplicateWithinOneList_CountsOnceAtBestRank()
    {
        var fused = ReciprocalRankFusion.Fuse([List("a", "b", "a")], k: 60);

        Assert.Equal(2, fused.Count);
        Assert.Equal(1.0 / 61, fused.Single(s => s.Clause.ClauseId == "a").Score, 12);
    }

    [Fact]
    public void Fuse_EqualScores_OrderedByClauseIdOrdinal()
    {
        var fused = ReciprocalRankFusion.Fuse([List("b"), List("B"), List("a")]);

        Assert.Equal(["B", "a", "b"], fused.Select(s => s.Clause.ClauseId));
    }

    [Fact]
    public void Fuse_NegativeK_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ReciprocalRankFusion.Fuse([List("a")], -1));

    [Fact]
    public void Fuse_NullLists_Throws() =>
        Assert.Throws<ArgumentNullException>(() => ReciprocalRankFusion.Fuse(null!));
}
