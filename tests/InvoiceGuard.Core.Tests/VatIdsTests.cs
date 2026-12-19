using InvoiceGuard.Core.Data;

namespace InvoiceGuard.Core.Tests;

public class VatIdsTests
{
    [Theory]
    [InlineData("BE 0123.456.789", "BE0123456789")]
    [InlineData("be0123456789", "BE0123456789")]
    [InlineData("  nl-8001.23.456 B01 ", "NL800123456B01")]
    public void Key_FormattedId_ReturnsUpperCaseLettersAndDigits(string input, string expected) =>
        Assert.Equal(expected, VatIds.Key(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("---")]
    [InlineData(" . / ")]
    public void Key_BlankOrNoAlphanumerics_ReturnsNull(string? input) =>
        Assert.Null(VatIds.Key(input));

    [Fact]
    public void Key_NonAsciiLetters_AreDropped() =>
        Assert.Equal("AB1", VatIds.Key("Aé B1"));

    [Fact]
    public void Key_AlreadyNormalised_IsUnchanged() =>
        Assert.Equal("BE0123456789", VatIds.Key("BE0123456789"));

    [Theory]
    [InlineData("BE 0123.456.789")]
    [InlineData("---")]
    [InlineData(null)]
    public void VatKey_SqlitePoDatabase_MatchesVatIds(string? input) =>
        Assert.Equal(VatIds.Key(input), SqlitePoDatabase.VatKey(input));
}
