using InvoiceGuard.Evals;

namespace InvoiceGuard.Evals.Tests;

public class EvalArgumentsTests
{
    [Fact]
    public void TryParse_NoArguments_UsesDefaultFolderAndZeroPause()
    {
        var ok = EvalArguments.TryParse([], out var parsed, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal("evals", parsed!.EvalsFolder);
        Assert.Equal(TimeSpan.Zero, parsed.Pause);
    }

    [Fact]
    public void TryParse_FolderOnly_SetsFolder()
    {
        Assert.True(EvalArguments.TryParse(["my-evals"], out var parsed, out _));
        Assert.Equal("my-evals", parsed!.EvalsFolder);
        Assert.Equal(TimeSpan.Zero, parsed.Pause);
    }

    [Fact]
    public void TryParse_PauseOnly_SetsPauseAndDefaultFolder()
    {
        Assert.True(EvalArguments.TryParse(["--pause", "20"], out var parsed, out _));
        Assert.Equal("evals", parsed!.EvalsFolder);
        Assert.Equal(TimeSpan.FromSeconds(20), parsed.Pause);
    }

    [Fact]
    public void TryParse_FolderThenPause_SetsBoth()
    {
        Assert.True(EvalArguments.TryParse(["f", "--pause", "5"], out var parsed, out _));
        Assert.Equal("f", parsed!.EvalsFolder);
        Assert.Equal(TimeSpan.FromSeconds(5), parsed.Pause);
    }

    [Fact]
    public void TryParse_PauseThenFolder_SetsBoth()
    {
        Assert.True(EvalArguments.TryParse(["--pause", "5", "f"], out var parsed, out _));
        Assert.Equal("f", parsed!.EvalsFolder);
        Assert.Equal(TimeSpan.FromSeconds(5), parsed.Pause);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("600", 600)]
    public void TryParse_PauseAtBounds_Accepted(string value, int seconds)
    {
        Assert.True(EvalArguments.TryParse(["--pause", value], out var parsed, out _));
        Assert.Equal(TimeSpan.FromSeconds(seconds), parsed!.Pause);
    }

    [Theory]
    [InlineData("601")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("")]
    [InlineData("+5")]
    [InlineData("99999999999")]
    public void TryParse_InvalidPauseValue_Rejected(string value)
    {
        var ok = EvalArguments.TryParse(["--pause", value], out var parsed, out var error);

        Assert.False(ok);
        Assert.Null(parsed);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TryParse_PauseWithoutValue_Rejected()
    {
        var ok = EvalArguments.TryParse(["--pause"], out var parsed, out var error);

        Assert.False(ok);
        Assert.Null(parsed);
        Assert.Contains("--pause", error);
    }

    [Fact]
    public void TryParse_UnknownFlag_RejectedNamingIt()
    {
        var ok = EvalArguments.TryParse(["--verbose"], out var parsed, out var error);

        Assert.False(ok);
        Assert.Null(parsed);
        Assert.Contains("--verbose", error);
    }

    [Fact]
    public void TryParse_SecondFolder_RejectedNamingIt()
    {
        var ok = EvalArguments.TryParse(["a", "b"], out var parsed, out var error);

        Assert.False(ok);
        Assert.Null(parsed);
        Assert.Contains("'b'", error);
    }

    [Fact]
    public void TryParse_NullArguments_Throws() =>
        Assert.Throws<ArgumentNullException>(() => EvalArguments.TryParse(null!, out _, out _));

    [Fact]
    public void TryParse_NoSuite_RunsAll()
    {
        Assert.True(EvalArguments.TryParse([], out var parsed, out _));
        Assert.Equal(EvalSuite.All, parsed!.Suite);
    }

    [Theory]
    [InlineData("all", nameof(EvalSuite.All))]
    [InlineData("invoices", nameof(EvalSuite.Invoices))]
    [InlineData("retrieval", nameof(EvalSuite.Retrieval))]
    public void TryParse_Suite_SetsSuite(string value, string expected)
    {
        Assert.True(EvalArguments.TryParse(["f", "--pause", "5", "--suite", value], out var parsed, out _));
        Assert.Equal(expected, parsed!.Suite.ToString());
        Assert.Equal("f", parsed.EvalsFolder);
    }

    [Theory]
    [InlineData("Retrieval")]
    [InlineData("rag")]
    public void TryParse_UnknownSuite_Fails(string value)
    {
        Assert.False(EvalArguments.TryParse(["--suite", value], out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Contains("--suite", error, StringComparison.Ordinal);
    }

    [Fact]
    public void TryParse_SuiteWithoutValue_Fails()
    {
        Assert.False(EvalArguments.TryParse(["--suite"], out _, out var error));
        Assert.Contains("--suite", error, StringComparison.Ordinal);
    }
}
