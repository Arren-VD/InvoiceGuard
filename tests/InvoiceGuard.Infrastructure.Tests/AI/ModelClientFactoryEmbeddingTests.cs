using InvoiceGuard.Core.Tests.Fixtures;
using InvoiceGuard.Infrastructure.AI;

namespace InvoiceGuard.Infrastructure.Tests.AI;

public class ModelClientFactoryEmbeddingTests
{
    [Fact]
    public void CreateEmbeddingClient_NullOptions_Throws() =>
        Assert.Throws<ArgumentNullException>(() => ModelClientFactory.CreateEmbeddingClient(null!));

    [Fact]
    public void CreateEmbeddingClient_NoRetrieval_ReturnsNull() =>
        Assert.Null(ModelClientFactory.CreateEmbeddingClient(TestOptions.Valid()));

    [Fact]
    public void CreateEmbeddingClient_UnknownProvider_ThrowsNamingProvider()
    {
        var options = TestOptions.ValidWithRetrieval();
        options.Retrieval!.EmbeddingProvider = "mystery";

        var ex = Assert.Throws<InvalidOperationException>(() => ModelClientFactory.CreateEmbeddingClient(options));

        Assert.Contains("mystery", ex.Message);
    }
}
