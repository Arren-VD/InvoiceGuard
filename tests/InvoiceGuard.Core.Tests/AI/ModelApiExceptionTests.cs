using InvoiceGuard.Core.AI;

namespace InvoiceGuard.Core.Tests.AI;

public class ModelApiExceptionTests
{
    [Fact]
    public void Constructor_AllArguments_ExposesThem()
    {
        var inner = new InvalidOperationException("inner");
        var ex = new ModelApiException(ModelErrorKind.RateLimited, "short", "raw detail", TimeSpan.FromSeconds(5), inner);

        Assert.Equal(ModelErrorKind.RateLimited, ex.Kind);
        Assert.Equal("short", ex.Message);
        Assert.Equal("raw detail", ex.Detail);
        Assert.Equal(TimeSpan.FromSeconds(5), ex.RetryAfter);
        Assert.Same(inner, ex.InnerException);
    }

    [Fact]
    public void Constructor_OptionalArgumentsOmitted_RetryAfterAndInnerAreNull()
    {
        var ex = new ModelApiException(ModelErrorKind.Other, "short", "detail");

        Assert.Null(ex.RetryAfter);
        Assert.Null(ex.InnerException);
    }

    [Fact]
    public void Message_DetailDiffers_IsTheShortTextNotTheDetail()
    {
        var ex = new ModelApiException(ModelErrorKind.Other, "short", "{\"raw\":\"json\"}");

        Assert.DoesNotContain("raw", ex.Message);
    }
}
