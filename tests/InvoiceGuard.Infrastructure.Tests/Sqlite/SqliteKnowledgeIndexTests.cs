using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;

namespace InvoiceGuard.Infrastructure.Tests.Sqlite;

public class SqliteKnowledgeIndexTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"ig-knowledge-{Guid.NewGuid():N}.db");
    private string Cs => $"Data Source={_path};Pooling=False";

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch { }
    }

    private SqliteKnowledgeIndex Index() => new(Cs);

    private static KnowledgeDocument Doc(string id = "contract-v1", string? vendor = "V1", DateOnly? from = null, DateOnly? to = null) =>
        new(id, "Supply agreement", vendor is null ? KnowledgeKind.Policy : KnowledgeKind.Contract, vendor, from, to, "x");

    private static EmbeddedClause Clause(KnowledgeDocument doc, string slug, string text, float[] vector, string section = "Section") =>
        new(new Clause($"{doc.DocumentId}#{slug}", doc.DocumentId, doc.Title, doc.Kind, doc.VendorId, doc.EffectiveFrom,
            doc.EffectiveTo, section, text), vector);

    private static readonly ClauseFilter V1 = new("V1", new DateOnly(2026, 3, 1));

    private static async Task Put(SqliteKnowledgeIndex index, KnowledgeDocument doc, string model = "m1", params (string Slug, string Text, float[] Vector)[] clauses) =>
        await index.ReplaceDocumentAsync(doc, "fp-" + doc.DocumentId, model,
            [.. clauses.Select(c => Clause(doc, c.Slug, c.Text, c.Vector))]);

    private object? Scalar(string sql)
    {
        using var c = new SqliteConnection(Cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    [Fact]
    public void Constructor_BlankConnectionString_Throws() =>
        Assert.Throws<ArgumentException>(() => new SqliteKnowledgeIndex(" "));

    [Fact]
    public async Task Constructor_CalledTwice_KeepsExistingData()
    {
        await Put(Index(), Doc(), "m1", ("a", "payment", [1f, 0f]));

        _ = Index();

        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM knowledge_clauses"));
    }

    [Fact]
    public async Task GetFingerprintsAsync_AfterReplace_ReturnsDocumentFingerprints()
    {
        var index = Index();
        await Put(index, Doc("a"), "m1", ("x", "text", [1f]));
        await Put(index, Doc("b"), "m1", ("x", "text", [1f]));

        var fingerprints = await index.GetFingerprintsAsync();

        Assert.Equal(new Dictionary<string, string> { ["a"] = "fp-a", ["b"] = "fp-b" }, fingerprints);
    }

    [Fact]
    public async Task GetFingerprintsAsync_EmptyIndex_ReturnsEmpty() =>
        Assert.Empty(await Index().GetFingerprintsAsync());

    [Fact]
    public async Task ReplaceDocumentAsync_SecondTime_RemovesOldClauses()
    {
        var index = Index();
        var doc = Doc();
        await Put(index, doc, "m1", ("old", "payment within thirty days", [1f, 0f]));

        await Put(index, doc, "m1", ("new", "something else entirely", [0f, 1f]));

        Assert.Empty(await index.SearchKeywordsAsync("payment", V1, 5));
        var hit = Assert.Single(await index.SearchKeywordsAsync("entirely", V1, 5));
        Assert.Equal("contract-v1#new", hit.Clause.ClauseId);
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM knowledge_clauses"));
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM knowledge_clauses_fts"));
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM knowledge_documents"));
    }

    [Fact]
    public async Task ReplaceDocumentAsync_ClauseOfAnotherDocument_ThrowsAndKeepsOldVersion()
    {
        var index = Index();
        var doc = Doc();
        await Put(index, doc, "m1", ("keep", "keep me", [1f]));

        await Assert.ThrowsAsync<ArgumentException>(() => index.ReplaceDocumentAsync(doc, "fp2", "m1",
            [Clause(Doc("other"), "x", "foreign", [1f])]));

        Assert.Equal("fp-contract-v1", (await index.GetFingerprintsAsync())["contract-v1"]);
        Assert.Single(await index.SearchKeywordsAsync("keep", V1, 5));
    }

    [Fact]
    public async Task ReplaceDocumentAsync_DuplicateClauseIds_RollsBackAndKeepsOldVersion()
    {
        var index = Index();
        var doc = Doc();
        await Put(index, doc, "m1", ("keep", "keep me", [1f]));

        await Assert.ThrowsAsync<SqliteException>(() => index.ReplaceDocumentAsync(doc, "fp2", "m1",
            [Clause(doc, "dup", "one", [1f]), Clause(doc, "dup", "two", [1f])]));

        Assert.Equal("fp-contract-v1", (await index.GetFingerprintsAsync())["contract-v1"]);
        Assert.Single(await index.SearchKeywordsAsync("keep", V1, 5));
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM knowledge_clauses"));
    }

    [Fact]
    public async Task RemoveDocumentAsync_ExistingDocument_RemovesClausesAndFingerprint()
    {
        var index = Index();
        await Put(index, Doc(), "m1", ("a", "payment terms", [1f]));

        await index.RemoveDocumentAsync("contract-v1");

        Assert.Empty(await index.GetFingerprintsAsync());
        Assert.Empty(await index.SearchKeywordsAsync("payment", V1, 5));
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM knowledge_clauses_fts"));
    }

    [Fact]
    public async Task RemoveDocumentAsync_UnknownDocument_DoesNothing()
    {
        var index = Index();
        await Put(index, Doc(), "m1", ("a", "payment terms", [1f]));

        await index.RemoveDocumentAsync("nope");

        Assert.Single(await index.GetFingerprintsAsync());
    }

    [Fact]
    public async Task SearchKeywordsAsync_MatchingWords_ReturnsClauseWithMetadata()
    {
        var index = Index();
        var doc = Doc(from: new DateOnly(2026, 1, 1), to: new DateOnly(2026, 12, 31));
        await Put(index, doc, "m1", ("pay", "Payment is due within 30 days", [1f]), ("fees", "No surcharge may be added", [1f]));

        var hits = await index.SearchKeywordsAsync("payment due days", V1, 5);

        var hit = Assert.Single(hits);
        Assert.Equal("contract-v1#pay", hit.Clause.ClauseId);
        Assert.Equal("Payment is due within 30 days", hit.Clause.Text);
        Assert.Equal("Supply agreement", hit.Clause.DocumentTitle);
        Assert.Equal(KnowledgeKind.Contract, hit.Clause.Kind);
        Assert.Equal("V1", hit.Clause.VendorId);
        Assert.Equal(new DateOnly(2026, 1, 1), hit.Clause.EffectiveFrom);
        Assert.Equal(new DateOnly(2026, 12, 31), hit.Clause.EffectiveTo);
    }

    [Fact]
    public async Task SearchKeywordsAsync_MoreMatchingTerms_RanksFirst()
    {
        var index = Index();
        await Put(index, Doc(), "m1",
            ("one", "payment only", [1f]), ("both", "payment surcharge fees", [1f]), ("none", "unrelated words", [1f]));

        var hits = await index.SearchKeywordsAsync("payment surcharge", V1, 5);

        Assert.Equal(["contract-v1#both", "contract-v1#one"], hits.Select(h => h.Clause.ClauseId));
        Assert.True(hits[0].Score > hits[1].Score);
    }

    [Fact]
    public async Task SearchKeywordsAsync_Limit_CapsResults()
    {
        var index = Index();
        await Put(index, Doc(), "m1", ("a", "payment a", [1f]), ("b", "payment b", [1f]), ("c", "payment c", [1f]));

        Assert.Equal(2, (await index.SearchKeywordsAsync("payment", V1, 2)).Count);
    }

    [Fact]
    public async Task SearchKeywordsAsync_OtherVendorsContract_IsNeverReturned()
    {
        var index = Index();
        await Put(index, Doc("contract-v2", "V2"), "m1", ("pay", "payment secret", [1f]));

        Assert.Empty(await index.SearchKeywordsAsync("payment", V1, 5));
    }

    [Fact]
    public async Task SearchKeywordsAsync_PolicyIsReturnedForAnyVendor()
    {
        var index = Index();
        await Put(index, Doc("policy-1", null), "m1", ("pay", "payment rule", [1f]));

        Assert.Single(await index.SearchKeywordsAsync("payment", V1, 5));
        Assert.Single(await index.SearchKeywordsAsync("payment", new ClauseFilter("V9", null), 5));
    }

    [Fact]
    public async Task SearchKeywordsAsync_NullFilterVendor_FindsPoliciesOnly()
    {
        var index = Index();
        await Put(index, Doc("policy-1", null), "m1", ("pay", "payment rule", [1f]));
        await Put(index, Doc("contract-v1", "V1"), "m1", ("pay", "payment contract", [1f]));

        var hits = await index.SearchKeywordsAsync("payment", new ClauseFilter(null, null), 5);

        Assert.Equal(["policy-1#pay"], hits.Select(h => h.Clause.ClauseId));
    }

    [Theory]
    [InlineData("2025-12-31", false)]
    [InlineData("2026-01-01", true)]
    [InlineData("2026-06-30", true)]
    [InlineData("2026-12-31", true)]
    [InlineData("2027-01-01", false)]
    public async Task SearchKeywordsAsync_AsOf_AppliesInclusiveEffectiveDates(string day, bool expected)
    {
        var index = Index();
        await Put(index, Doc(from: new DateOnly(2026, 1, 1), to: new DateOnly(2026, 12, 31)), "m1", ("pay", "payment", [1f]));

        var hits = await index.SearchKeywordsAsync("payment", new ClauseFilter("V1", DateOnly.Parse(day)), 5);

        Assert.Equal(expected, hits.Count == 1);
    }

    [Fact]
    public async Task SearchKeywordsAsync_NullAsOf_IgnoresDates()
    {
        var index = Index();
        await Put(index, Doc(from: new DateOnly(2030, 1, 1)), "m1", ("pay", "payment", [1f]));

        Assert.Single(await index.SearchKeywordsAsync("payment", new ClauseFilter("V1", null), 5));
    }

    [Theory]
    [InlineData("\"quoted\" payment")]
    [InlineData("NEAR(payment surcharge, 2)")]
    [InlineData("pay*")]
    [InlineData("search_text:payment")]
    [InlineData("(payment OR (fees")]
    [InlineData("payment AND NOT fees")]
    [InlineData("a\"b'c")]
    [InlineData("-payment ^fees")]
    public async Task SearchKeywordsAsync_FtsSyntaxInQuery_DoesNotThrow(string query)
    {
        var index = Index();
        await Put(index, Doc(), "m1", ("pay", "payment fees", [1f]));

        var ex = await Record.ExceptionAsync(() => index.SearchKeywordsAsync(query, V1, 5));

        Assert.Null(ex);
    }

    [Fact]
    public async Task SearchKeywordsAsync_OperatorWordsAreSearchedAsTerms()
    {
        var index = Index();
        await Put(index, Doc(), "m1", ("near", "the near rule", [1f]), ("other", "unrelated", [1f]));

        var hits = await index.SearchKeywordsAsync("NEAR", V1, 5);

        Assert.Equal(["contract-v1#near"], hits.Select(h => h.Clause.ClauseId));
    }

    [Theory]
    [InlineData("what is the")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("*** ()")]
    public async Task SearchKeywordsAsync_NoUsableTerms_ReturnsEmpty(string query)
    {
        var index = Index();
        await Put(index, Doc(), "m1", ("pay", "what is the payment", [1f]));

        Assert.Empty(await index.SearchKeywordsAsync(query, V1, 5));
    }

    [Fact]
    public async Task SearchKeywordsAsync_LimitBelowOne_Throws() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Index().SearchKeywordsAsync("x", V1, 0));

    [Fact]
    public async Task SearchKeywordsAsync_AccentedWord_MatchesWithoutAccent()
    {
        var index = Index();
        await Put(index, Doc(), "m1", ("pay", "paiement dû sous trente jours à réception", [1f]));

        Assert.Single(await index.SearchKeywordsAsync("reception", V1, 5));
    }

    [Fact]
    public async Task SearchVectorsAsync_RanksByCosineSimilarity()
    {
        var index = Index();
        await Put(index, Doc(), "m1", ("far", "x", [0f, 1f]), ("near", "y", [1f, 0.1f]), ("same", "z", [2f, 0f]));

        var hits = await index.SearchVectorsAsync([1f, 0f], "m1", V1, 5);

        Assert.Equal(["contract-v1#same", "contract-v1#near", "contract-v1#far"], hits.Select(h => h.Clause.ClauseId));
        Assert.Equal(1.0, hits[0].Score, 6);
        Assert.Equal(0.0, hits[2].Score, 6);
    }

    [Fact]
    public async Task SearchVectorsAsync_OnlyComparesClausesOfTheSameEmbeddingModel()
    {
        var index = Index();
        await Put(index, Doc("contract-v1"), "m1", ("a", "x", [1f, 0f]));
        await Put(index, Doc("policy-1", null), "m2", ("b", "y", [1f, 0f]));

        var hits = await index.SearchVectorsAsync([1f, 0f], "m2", V1, 5);

        Assert.Equal(["policy-1#b"], hits.Select(h => h.Clause.ClauseId));
    }

    [Fact]
    public async Task SearchVectorsAsync_RespectsVendorAndDateFilter()
    {
        var index = Index();
        await Put(index, Doc("contract-v2", "V2"), "m1", ("a", "x", [1f, 0f]));
        await Put(index, Doc("contract-old", "V1", to: new DateOnly(2025, 12, 31)), "m1", ("b", "x", [1f, 0f]));
        await Put(index, Doc("contract-v1", "V1"), "m1", ("c", "x", [1f, 0f]));

        var hits = await index.SearchVectorsAsync([1f, 0f], "m1", V1, 5);

        Assert.Equal(["contract-v1#c"], hits.Select(h => h.Clause.ClauseId));
    }

    [Fact]
    public async Task SearchVectorsAsync_Limit_KeepsTheBest()
    {
        var index = Index();
        await Put(index, Doc(), "m1", ("a", "x", [0f, 1f]), ("b", "y", [1f, 0f]), ("c", "z", [1f, 1f]));

        var hits = await index.SearchVectorsAsync([1f, 0f], "m1", V1, 2);

        Assert.Equal(["contract-v1#b", "contract-v1#c"], hits.Select(h => h.Clause.ClauseId));
    }

    [Fact]
    public async Task SearchVectorsAsync_DifferentDimensionOrZeroVector_AreSkipped()
    {
        var index = Index();
        await Put(index, Doc(), "m1", ("short", "x", [1f]), ("zero", "y", [0f, 0f]), ("ok", "z", [1f, 0f]));

        var hits = await index.SearchVectorsAsync([1f, 0f], "m1", V1, 5);

        Assert.Equal(["contract-v1#ok"], hits.Select(h => h.Clause.ClauseId));
    }

    [Fact]
    public async Task SearchVectorsAsync_ZeroQueryVector_ReturnsEmpty()
    {
        var index = Index();
        await Put(index, Doc(), "m1", ("a", "x", [1f, 0f]));

        Assert.Empty(await index.SearchVectorsAsync([0f, 0f], "m1", V1, 5));
    }

    [Fact]
    public async Task SearchVectorsAsync_EqualScores_OrderedByClauseId()
    {
        var index = Index();
        await Put(index, Doc(), "m1", ("b", "x", [1f, 0f]), ("a", "y", [1f, 0f]));

        var hits = await index.SearchVectorsAsync([1f, 0f], "m1", V1, 5);

        Assert.Equal(["contract-v1#a", "contract-v1#b"], hits.Select(h => h.Clause.ClauseId));
    }

    [Fact]
    public void ToBlobFromBlob_Vector_RoundTripsExactly()
    {
        float[] vector = [0f, -1.5f, 3.14159f, float.MaxValue, float.Epsilon, 1e-20f];

        Assert.Equal(vector, SqliteKnowledgeIndex.FromBlob(SqliteKnowledgeIndex.ToBlob(vector)));
    }

    [Fact]
    public void ToBlob_Vector_Uses4BytesPerValue() =>
        Assert.Equal(12, SqliteKnowledgeIndex.ToBlob([1f, 2f, 3f]).Length);

    [Fact]
    public void ToBlobFromBlob_EmptyVector_RoundTrips() =>
        Assert.Empty(SqliteKnowledgeIndex.FromBlob(SqliteKnowledgeIndex.ToBlob([])));

    [Fact]
    public void Cosine_IdenticalDirection_IsOne() =>
        Assert.Equal(1.0, SqliteKnowledgeIndex.Cosine([1f, 2f], [2f, 4f])!.Value, 9);

    [Fact]
    public void Cosine_Opposite_IsMinusOne() =>
        Assert.Equal(-1.0, SqliteKnowledgeIndex.Cosine([1f, 2f], [-1f, -2f])!.Value, 9);

    [Fact]
    public void Cosine_Orthogonal_IsZero() =>
        Assert.Equal(0.0, SqliteKnowledgeIndex.Cosine([1f, 0f], [0f, 1f])!.Value, 9);

    [Fact]
    public void Cosine_DifferentLengths_IsNull() =>
        Assert.Null(SqliteKnowledgeIndex.Cosine([1f, 0f], [1f]));

    [Fact]
    public void Cosine_ZeroVector_IsNull()
    {
        Assert.Null(SqliteKnowledgeIndex.Cosine([0f, 0f], [1f, 1f]));
        Assert.Null(SqliteKnowledgeIndex.Cosine([1f, 1f], [0f, 0f]));
    }

    [Fact]
    public void Cosine_EmptyVectors_IsNull() =>
        Assert.Null(SqliteKnowledgeIndex.Cosine([], []));

    [Fact]
    public void ToFtsQuery_Words_AreQuotedAndJoinedWithOr() =>
        Assert.Equal("\"payment\" OR \"terms\"", SqliteKnowledgeIndex.ToFtsQuery("Payment, TERMS!"));

    [Fact]
    public void ToFtsQuery_RepeatedWords_AreDeduplicated() =>
        Assert.Equal("\"fees\"", SqliteKnowledgeIndex.ToFtsQuery("fees fees FEES"));

    [Fact]
    public void ToFtsQuery_ManyWords_AreCappedAt32() =>
        Assert.Equal(32, SqliteKnowledgeIndex.ToFtsQuery(string.Join(' ', Enumerable.Range(0, 60).Select(i => $"word{i}")))!
            .Split(" OR ").Length);

    [Fact]
    public void ToFtsQuery_OnlyStopWordsOrSingleLetters_IsNull() =>
        Assert.Null(SqliteKnowledgeIndex.ToFtsQuery("the of x"));
}
