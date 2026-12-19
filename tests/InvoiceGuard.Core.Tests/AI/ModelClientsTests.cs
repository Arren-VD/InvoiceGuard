using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Tests.Fixtures;

namespace InvoiceGuard.Core.Tests.AI;

public class ModelClientsTests
{
    [Fact]
    public void Create_NullOptions_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => ModelClients.Create(null!));
    }

    [Fact]
    public void Create_UnknownProvider_ThrowsInvalidOperationNamingProvider()
    {
        var options = TestOptions.Valid();
        options.Provider = "mystery";

        var ex = Assert.Throws<InvalidOperationException>(() => ModelClients.Create(options));

        Assert.Contains("mystery", ex.Message);
    }
}
