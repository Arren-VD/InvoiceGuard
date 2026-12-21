using InvoiceGuard.Core.AI;

namespace InvoiceGuard.Core.Tests.AI;

public class PromptTextTests
{
    [Theory]
    [InlineData("a & b", "a &amp; b")]
    [InlineData("<tag>", "&lt;tag&gt;")]
    [InlineData("&lt;", "&amp;lt;")]
    [InlineData("plain", "plain")]
    [InlineData("", "")]
    public void EscapeForTag_Input_EscapesAmpersandFirstThenBrackets(string input, string expected) =>
        Assert.Equal(expected, PromptText.EscapeForTag(input));
}
