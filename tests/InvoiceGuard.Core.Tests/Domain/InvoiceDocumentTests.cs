using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.Tests.Domain;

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

    private static byte[] Ascii(string s) => System.Text.Encoding.ASCII.GetBytes(s);

    private static byte[] Webp() => [.. Ascii("RIFF"), 1, 2, 3, 4, .. Ascii("WEBP")];

    public static TheoryData<byte[], string> KnownContent => new()
    {
        { Ascii("%PDF-1.7"), "application/pdf" },
        { Ascii("%PDF-"), "application/pdf" },
        { [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], "image/png" },
        { [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9, 9], "image/png" },
        { [0xFF, 0xD8, 0xFF], "image/jpeg" },
        { [0xFF, 0xD8, 0xFF, 0xE0, 0x00], "image/jpeg" },
        { Ascii("GIF87a"), "image/gif" },
        { Ascii("GIF89a"), "image/gif" },
        { Webp(), "image/webp" },
        { [.. Webp(), 0x00, 0x01], "image/webp" },
    };

    public static TheoryData<byte[]> UnknownContent => new()
    {
        { Array.Empty<byte>() },
        { Ascii("%PDF") },
        { Ascii("hello, this is text") },
        { [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A] },
        { [0xFF, 0xD8] },
        { Ascii("GIF88a") },
        { Ascii("GIF89") },
        { Ascii("RIFF") },
        { [.. Ascii("RIFF"), 1, 2, 3, 4, .. Ascii("WEB")] },
        { [.. Ascii("RIFF"), 1, 2, 3, 4, .. Ascii("WAVE")] },
        { [0x00, .. Ascii("%PDF-")] },
    };

    [Theory]
    [MemberData(nameof(KnownContent))]
    public void DetectMediaType_KnownMagicBytes_ReturnsMediaType(byte[] content, string expected) =>
        Assert.Equal(expected, InvoiceDocument.DetectMediaType(content));

    [Theory]
    [MemberData(nameof(UnknownContent))]
    public void DetectMediaType_UnknownOrTruncatedContent_ReturnsNull(byte[] content) =>
        Assert.Null(InvoiceDocument.DetectMediaType(content));

    [Fact]
    public void FromUpload_PdfBytes_ReturnsPdfDocument()
    {
        var bytes = Ascii("%PDF-1.4 body");

        var doc = InvoiceDocument.FromUpload("inv.pdf", bytes);

        Assert.NotNull(doc);
        Assert.Equal("application/pdf", doc.MediaType);
        Assert.True(doc.IsPdf);
        Assert.Equal("inv.pdf", doc.FileName);
    }

    [Fact]
    public void FromUpload_PdfBytesNamedPng_UsesContentNotExtension()
    {
        var doc = InvoiceDocument.FromUpload("photo.png", Ascii("%PDF-1.4"));

        Assert.Equal("application/pdf", doc!.MediaType);
    }

    [Fact]
    public void FromUpload_PngBytesNamedPdf_UsesContentNotExtension()
    {
        var doc = InvoiceDocument.FromUpload("invoice.pdf", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        Assert.Equal("image/png", doc!.MediaType);
    }

    [Fact]
    public void FromUpload_TextBytesNamedPdf_ReturnsNull() =>
        Assert.Null(InvoiceDocument.FromUpload("invoice.pdf", Ascii("not a pdf")));

    [Fact]
    public void FromUpload_EmptyContent_ReturnsNull() =>
        Assert.Null(InvoiceDocument.FromUpload("invoice.pdf", []));

    [Fact]
    public void FromUpload_TruncatedMagic_ReturnsNull() =>
        Assert.Null(InvoiceDocument.FromUpload("invoice.pdf", Ascii("%PDF")));

    [Fact]
    public void FromUpload_NullContent_ThrowsArgumentNull() =>
        Assert.Throws<ArgumentNullException>(() => InvoiceDocument.FromUpload("a.pdf", null!));

    [Fact]
    public void FromUpload_ContentGiven_KeepsSameBytes()
    {
        var bytes = Ascii("%PDF-1.4 xyz");

        var doc = InvoiceDocument.FromUpload("a.pdf", bytes);

        Assert.Same(bytes, doc!.Content);
    }

    [Theory]
    [InlineData("dir/evil.pdf", "evil.pdf")]
    [InlineData("../../evil.pdf", "evil.pdf")]
    [InlineData("a/b/c/evil.pdf", "evil.pdf")]
    [InlineData("plain.pdf", "plain.pdf")]
    public void FromUpload_NameWithDirectories_ReducedToFileName(string name, string expected)
    {
        var doc = InvoiceDocument.FromUpload(name, Ascii("%PDF-1"));

        Assert.Equal(expected, doc!.FileName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("some/dir/")]
    public void FromUpload_BlankName_BecomesUpload(string? name)
    {
        var doc = InvoiceDocument.FromUpload(name!, Ascii("%PDF-1"));

        Assert.Equal("upload", doc!.FileName);
    }

    [Fact]
    public void FromUpload_WebpBytes_ReturnsWebpDocument()
    {
        var doc = InvoiceDocument.FromUpload("x.bin", Webp());

        Assert.Equal("image/webp", doc!.MediaType);
    }

    [Fact]
    public void IsPdf_PdfMediaType_IsTrue() =>
        Assert.True(new InvoiceDocument("a.pdf", "application/pdf", []).IsPdf);

    [Fact]
    public void IsPdf_ImageMediaType_IsFalse() =>
        Assert.False(new InvoiceDocument("a.png", "image/png", []).IsPdf);
}
