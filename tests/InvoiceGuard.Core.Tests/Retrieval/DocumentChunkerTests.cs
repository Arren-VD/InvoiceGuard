using InvoiceGuard.Core.Retrieval;

namespace InvoiceGuard.Core.Tests.Retrieval;

public class DocumentChunkerTests
{
    private static KnowledgeDocument Doc(string text, string id = "doc-1") => new(id, "Title", KnowledgeKind.Contract, "V1",
        new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), text);

    [Fact]
    public void Split_TwoSections_GivesOneClauseEachWithSlugIds()
    {
        var clauses = DocumentChunker.Split(Doc("# Title\n\n## 1. Payment terms\nPay in 30 days.\n\n## Fees\nNo fees."), 1000);

        Assert.Equal(["doc-1#1-payment-terms", "doc-1#fees"], clauses.Select(c => c.ClauseId));
        Assert.Equal("1. Payment terms", clauses[0].Section);
        Assert.Equal("Pay in 30 days.", clauses[0].Text);
        Assert.Equal("No fees.", clauses[1].Text);
    }

    [Fact]
    public void Split_TitleLine_IsDropped()
    {
        var clauses = DocumentChunker.Split(Doc("# Big title\n## A\nText."), 1000);

        var clause = Assert.Single(clauses);
        Assert.DoesNotContain("Big title", clause.Text);
    }

    [Fact]
    public void Split_TextBeforeFirstHeading_IsIntroductionSection()
    {
        var clauses = DocumentChunker.Split(Doc("Preamble text.\n\n## A\nBody."), 1000);

        Assert.Equal("Introduction", clauses[0].Section);
        Assert.Equal("doc-1#introduction", clauses[0].ClauseId);
        Assert.Equal("Preamble text.", clauses[0].Text);
    }

    [Fact]
    public void Split_OnlyTitleBeforeFirstHeading_HasNoIntroduction()
    {
        var clauses = DocumentChunker.Split(Doc("# Title\n\n## A\nBody."), 1000);

        Assert.DoesNotContain(clauses, c => c.Section == "Introduction");
    }

    [Fact]
    public void Split_LongSection_SplitsByParagraphWithNumberedIds()
    {
        var p = new string('a', 80);
        var clauses = DocumentChunker.Split(Doc($"## Big\n{p}\n\n{p}\n\n{p}"), 100);

        Assert.Equal(["doc-1#big", "doc-1#big-2", "doc-1#big-3"], clauses.Select(c => c.ClauseId));
        Assert.All(clauses, c => Assert.Equal("Big", c.Section));
    }

    [Fact]
    public void Split_ShortParagraphs_ArePackedTogether()
    {
        var clauses = DocumentChunker.Split(Doc("## Big\nOne.\n\nTwo.\n\nThree."), 1000);

        var clause = Assert.Single(clauses);
        Assert.Equal("One.\nTwo.\nThree.", clause.Text);
    }

    [Fact]
    public void Split_TooLongParagraph_IsSplitAtSentenceEnds()
    {
        var s1 = new string('a', 60) + ".";
        var s2 = new string('b', 60) + ".";
        var clauses = DocumentChunker.Split(Doc($"## Big\n{s1} {s2}"), 100);

        Assert.Equal([s1, s2], clauses.Select(c => c.Text));
    }

    [Fact]
    public void Split_TooLongSentence_IsHardCut()
    {
        var clauses = DocumentChunker.Split(Doc($"## Big\n{new string('x', 250)}"), 100);

        Assert.Equal(3, clauses.Count);
        Assert.Equal(250, clauses.Sum(c => c.Text.Length));
    }

    [Fact]
    public void Split_AnyInput_EveryClauseFitsMaxChars()
    {
        var text = "## A\n" + string.Join("\n\n", Enumerable.Range(0, 20).Select(i => new string('w', 30 + i * 7) + ". " + new string('z', 90)))
                   + "\n\n## B\n" + new string('q', 500);

        var clauses = DocumentChunker.Split(Doc(text), 120);

        Assert.All(clauses, c => Assert.True(c.Text.Length <= 120, $"{c.ClauseId} has {c.Text.Length} chars"));
    }

    [Fact]
    public void Split_SameDocumentTwice_GivesSameIdsAndTexts()
    {
        var doc = Doc("## A\nOne.\n\n## B\n" + new string('y', 300));

        var first = DocumentChunker.Split(doc, 100);
        var second = DocumentChunker.Split(doc, 100);

        Assert.Equal(first, second);
    }

    [Fact]
    public void Split_DuplicateHeadings_GetUniqueIds()
    {
        var clauses = DocumentChunker.Split(Doc("## Fees\nOne.\n\n## Fees\nTwo."), 1000);

        Assert.Equal(2, clauses.Select(c => c.ClauseId).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Split_Clauses_CopyDocumentMetadata()
    {
        var clause = Assert.Single(DocumentChunker.Split(Doc("## A\nText."), 1000));

        Assert.Equal("doc-1", clause.DocumentId);
        Assert.Equal("Title", clause.DocumentTitle);
        Assert.Equal(KnowledgeKind.Contract, clause.Kind);
        Assert.Equal("V1", clause.VendorId);
        Assert.Equal(new DateOnly(2026, 1, 1), clause.EffectiveFrom);
        Assert.Equal(new DateOnly(2026, 12, 31), clause.EffectiveTo);
    }

    [Fact]
    public void Split_HeadingWithOnlySymbols_UsesFallbackSlug()
    {
        var clause = Assert.Single(DocumentChunker.Split(Doc("## ***\nText."), 1000));

        Assert.Equal("doc-1#section", clause.ClauseId);
    }

    [Fact]
    public void Split_CrLfText_Works()
    {
        var clauses = DocumentChunker.Split(Doc("## A\r\nOne.\r\n\r\nTwo."), 1000);

        Assert.DoesNotContain('\r', clauses[0].Text);
    }

    [Fact]
    public void Split_MaxCharsZero_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => DocumentChunker.Split(Doc("## A\nx"), 0));

    [Fact]
    public void SearchText_Clause_ContainsTitleSectionAndText()
    {
        var clause = Assert.Single(DocumentChunker.Split(Doc("## Payment\nPay in 30 days."), 1000));

        Assert.Contains("Title", clause.SearchText);
        Assert.Contains("Payment", clause.SearchText);
        Assert.Contains("Pay in 30 days.", clause.SearchText);
    }
}
