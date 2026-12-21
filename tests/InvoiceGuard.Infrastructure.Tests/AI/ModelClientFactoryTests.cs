using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Tests.Fixtures;
using InvoiceGuard.Infrastructure.AI;

namespace InvoiceGuard.Infrastructure.Tests.AI;

public class ModelClientFactoryTests
{
    [Fact]
    public void Create_NullOptions_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => ModelClientFactory.Create(null!));
    }

    [Fact]
    public void Create_UnknownProvider_ThrowsInvalidOperationNamingProvider()
    {
        var options = TestOptions.Valid();
        options.Provider = "mystery";

        var ex = Assert.Throws<InvalidOperationException>(() => ModelClientFactory.Create(options));

        Assert.Contains("mystery", ex.Message);
    }

    [Fact]
    public void CreateFallback_NullOptions_Throws() =>
        Assert.Throws<ArgumentNullException>(() => ModelClientFactory.CreateFallback(null!));

    [Fact]
    public void CreateFallback_NoFallbackConfigured_ReturnsNull()
    {
        var options = TestOptions.Valid();
        options.Fallback = null;

        Assert.Null(ModelClientFactory.CreateFallback(options));
    }

    [Fact]
    public void CreateFallback_AnthropicFallback_ReturnsAnthropicClientWithConfiguredModel()
    {
        var options = TestOptions.Valid();
        options.Fallback = new FallbackModelSettings { Provider = "anthropic", Model = "big-model" };

        var fallback = ModelClientFactory.CreateFallback(options);

        Assert.NotNull(fallback);
        Assert.Equal("big-model", fallback.Model);
        Assert.IsType<AnthropicModelClient>(fallback.Client);
    }

    [Fact]
    public void CreateFallback_UnknownFallbackProvider_ThrowsNamingProvider()
    {
        var options = TestOptions.Valid();
        options.Fallback = new FallbackModelSettings { Provider = "mystery", Model = "big-model" };

        var ex = Assert.Throws<InvalidOperationException>(() => ModelClientFactory.CreateFallback(options));

        Assert.Contains("mystery", ex.Message);
    }
}
