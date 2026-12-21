using InvoiceGuard.Core.Retrieval;

namespace InvoiceGuard.Core.Tests.Retrieval;

public class KnowledgeDocumentParserTests
{
    private const string Contract = """
        ---
        id: contract-moonbeam-2026
        title: Moonbeam supply agreement
        kind: contract
        vendor: V1
        effective_from: 2026-01-01
        effective_to: 2026-12-31
        ---
        ## Payment
        Pay within 30 days.
        """;

    private static string Doc(string front, string body = "## A\nText.") => $"---\n{front}\n---\n{body}";

    private const string Minimal = "id: policy-one\ntitle: Policy\nkind: policy";

    private static void AssertInvalid(string text, string expectedPart)
    {
        var ex = Assert.Throws<FormatException>(() => KnowledgeDocumentParser.Parse("file.md", text));
        Assert.Contains("file.md", ex.Message);
        Assert.Contains(expectedPart, ex.Message);
    }

    [Fact]
    public void Parse_ValidContract_ReadsAllFields()
    {
        var doc = KnowledgeDocumentParser.Parse("c.md", Contract);

        Assert.Equal("contract-moonbeam-2026", doc.DocumentId);
        Assert.Equal("Moonbeam supply agreement", doc.Title);
        Assert.Equal(KnowledgeKind.Contract, doc.Kind);
        Assert.Equal("V1", doc.VendorId);
        Assert.Equal(new DateOnly(2026, 1, 1), doc.EffectiveFrom);
        Assert.Equal(new DateOnly(2026, 12, 31), doc.EffectiveTo);
        Assert.Equal("## Payment\nPay within 30 days.", doc.Text);
    }

    [Fact]
    public void Parse_PolicyWithoutDates_HasNullVendorAndDates()
    {
        var doc = KnowledgeDocumentParser.Parse("p.md", Doc(Minimal));

        Assert.Equal(KnowledgeKind.Policy, doc.Kind);
        Assert.Null(doc.VendorId);
        Assert.Null(doc.EffectiveFrom);
        Assert.Null(doc.EffectiveTo);
    }

    [Fact]
    public void Parse_CrLfLineEndings_Works()
    {
        var doc = KnowledgeDocumentParser.Parse("c.md", Contract.ReplaceLineEndings("\r\n"));

        Assert.Equal("contract-moonbeam-2026", doc.DocumentId);
        Assert.DoesNotContain('\r', doc.Text);
    }

    [Fact]
    public void Parse_NoLeadingDashes_ThrowsNamingSource() =>
        AssertInvalid("id: x\n---\nbody", "---");

    [Fact]
    public void Parse_NoClosingDashes_Throws() =>
        AssertInvalid("---\nid: policy-one\ntitle: P\nkind: policy\n", "closing");

    [Fact]
    public void Parse_UnknownKey_Throws() =>
        AssertInvalid(Doc(Minimal + "\ncolour: red"), "colour");

    [Fact]
    public void Parse_LineWithoutColon_Throws() =>
        AssertInvalid(Doc(Minimal + "\njunk"), "junk");

    [Fact]
    public void Parse_DuplicateKey_Throws() =>
        AssertInvalid(Doc(Minimal + "\ntitle: Again"), "twice");

    [Theory]
    [InlineData("Policy-One")]
    [InlineData("policy one")]
    [InlineData("-policy")]
    [InlineData("policy--one")]
    public void Parse_BadId_Throws(string id) =>
        AssertInvalid(Doc($"id: {id}\ntitle: P\nkind: policy"), "id");

    [Fact]
    public void Parse_ContractWithoutVendor_Throws() =>
        AssertInvalid(Doc("id: c-1\ntitle: C\nkind: contract"), "vendor");

    [Fact]
    public void Parse_PolicyWithVendor_Throws() =>
        AssertInvalid(Doc(Minimal + "\nvendor: V1"), "vendor");

    [Fact]
    public void Parse_UnknownKind_Throws() =>
        AssertInvalid(Doc("id: c-1\ntitle: C\nkind: memo"), "kind");

    [Theory]
    [InlineData("effective_from: 01/02/2026")]
    [InlineData("effective_to: 2026-13-01")]
    [InlineData("effective_from: 2026-1-1")]
    public void Parse_BadDate_Throws(string line) =>
        AssertInvalid(Doc(Minimal + "\n" + line), "YYYY-MM-DD");

    [Fact]
    public void Parse_FromAfterTo_Throws() =>
        AssertInvalid(Doc(Minimal + "\neffective_from: 2026-05-01\neffective_to: 2026-04-30"), "after");

    [Fact]
    public void Parse_FromEqualsTo_IsValid()
    {
        var doc = KnowledgeDocumentParser.Parse("p.md", Doc(Minimal + "\neffective_from: 2026-05-01\neffective_to: 2026-05-01"));
        Assert.Equal(doc.EffectiveFrom, doc.EffectiveTo);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n  ")]
    public void Parse_EmptyBody_Throws(string body) =>
        AssertInvalid(Doc(Minimal, body), "no text");

    [Fact]
    public void Parse_MissingTitle_Throws() =>
        AssertInvalid(Doc("id: policy-one\nkind: policy"), "title");

    [Fact]
    public void Parse_MissingId_Throws() =>
        AssertInvalid(Doc("title: P\nkind: policy"), "id");

    [Fact]
    public void Parse_NullText_Throws() =>
        Assert.Throws<ArgumentNullException>(() => KnowledgeDocumentParser.Parse("x", null!));
}
