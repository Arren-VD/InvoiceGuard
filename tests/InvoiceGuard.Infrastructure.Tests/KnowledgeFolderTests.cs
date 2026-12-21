using InvoiceGuard.Core.Retrieval;

namespace InvoiceGuard.Infrastructure.Tests;

public class KnowledgeFolderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ig-knowledge-{Guid.NewGuid():N}");

    public KnowledgeFolderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static string Valid(string id, string kind = "policy") =>
        $"---\nid: {id}\ntitle: Title {id}\nkind: {kind}\n---\n## A\nSome text.";

    private void Write(string name, string text) => File.WriteAllText(Path.Combine(_dir, name), text);

    [Fact]
    public async Task LoadAsync_MarkdownFiles_AreLoadedSortedByFileName()
    {
        Write("b.md", Valid("doc-b"));
        Write("a.md", Valid("doc-a"));
        Write("c.md", Valid("doc-c"));

        var documents = await KnowledgeFolder.LoadAsync(_dir);

        Assert.Equal(["doc-a", "doc-b", "doc-c"], documents.Select(d => d.DocumentId));
    }

    [Fact]
    public async Task LoadAsync_OtherFilesAndSubfolders_AreIgnored()
    {
        Write("a.md", Valid("doc-a"));
        Write("notes.txt", "not a document");
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllText(Path.Combine(_dir, "sub", "b.md"), Valid("doc-b"));

        var documents = await KnowledgeFolder.LoadAsync(_dir);

        Assert.Equal(["doc-a"], documents.Select(d => d.DocumentId));
    }

    [Fact]
    public async Task LoadAsync_EmptyFolder_ReturnsEmpty() =>
        Assert.Empty(await KnowledgeFolder.LoadAsync(_dir));

    [Fact]
    public async Task LoadAsync_MissingFolder_ThrowsDirectoryNotFound() =>
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => KnowledgeFolder.LoadAsync(Path.Combine(_dir, "nope")));

    [Fact]
    public async Task LoadAsync_BlankFolder_Throws() =>
        await Assert.ThrowsAsync<ArgumentException>(() => KnowledgeFolder.LoadAsync(" "));

    [Fact]
    public async Task LoadAsync_FileTooLarge_ThrowsFormatExceptionNamingFile()
    {
        File.WriteAllBytes(Path.Combine(_dir, "huge.md"), new byte[KnowledgeFolder.MaxFileBytes + 1]);

        var ex = await Assert.ThrowsAsync<FormatException>(() => KnowledgeFolder.LoadAsync(_dir));

        Assert.Contains("huge.md", ex.Message);
    }

    [Fact]
    public async Task LoadAsync_InvalidDocument_ThrowsFormatExceptionNamingFile()
    {
        Write("good.md", Valid("doc-a"));
        Write("bad.md", "no front matter");

        var ex = await Assert.ThrowsAsync<FormatException>(() => KnowledgeFolder.LoadAsync(_dir));

        Assert.Contains("bad.md", ex.Message);
    }

    [Fact]
    public async Task LoadAsync_ContractFile_ParsesMetadata()
    {
        Write("c.md", "---\nid: contract-v1\ntitle: C\nkind: contract\nvendor: V1\n---\n## A\nText.");

        var doc = Assert.Single(await KnowledgeFolder.LoadAsync(_dir));

        Assert.Equal(KnowledgeKind.Contract, doc.Kind);
        Assert.Equal("V1", doc.VendorId);
    }
}
