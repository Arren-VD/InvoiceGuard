using InvoiceGuard.Core.AI;

namespace InvoiceGuard.Core.Tests.AI;

public class InvoiceDocumentTests
{
    [Theory]
    [InlineData("a.pdf", "application/pdf")]
    [InlineData("a.png", "image/png")]
    [InlineData("a.jpg", "image/jpeg")]
    [InlineData("a.jpeg", "image/jpeg")]
    [InlineData("a.webp", "image/webp")]
    [InlineData("a.gif", "image/gif")]
    [InlineData("A.PDF", "application/pdf")]
    [InlineData("scan.JpEg", "image/jpeg")]
    public async Task FromFileAsync_SupportedExtension_MapsMediaTypeAndReadsBytes(string name, string media)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, name);
            await File.WriteAllBytesAsync(path, [1, 2, 3]);

            var doc = await InvoiceDocument.FromFileAsync(path);

            Assert.Equal(media, doc.MediaType);
            Assert.Equal(name, doc.FileName);
            Assert.Equal(new byte[] { 1, 2, 3 }, doc.Content);
            Assert.True(InvoiceDocument.IsSupported(path));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("a.docx")]
    [InlineData("noext")]
    public async Task FromFileAsync_UnsupportedExtension_ThrowsNotSupported(string name)
    {
        Assert.False(InvoiceDocument.IsSupported(name));
        await Assert.ThrowsAsync<NotSupportedException>(() => InvoiceDocument.FromFileAsync(name));
    }

    [Fact]
    public void IsPdf_PdfMediaType_IsTrue() =>
        Assert.True(new InvoiceDocument("a.pdf", "application/pdf", []).IsPdf);

    [Fact]
    public void IsPdf_ImageMediaType_IsFalse() =>
        Assert.False(new InvoiceDocument("a.png", "image/png", []).IsPdf);
}
