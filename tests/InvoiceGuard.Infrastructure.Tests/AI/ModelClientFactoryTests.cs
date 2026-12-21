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
}
