using InvoiceGuard.Core.Configuration;
using Microsoft.Extensions.Configuration;

namespace InvoiceGuard.Infrastructure.Tests;

public class InvoiceGuardConfigurationTests
{
    [Fact]
    public void AddInvoiceGuardSettings_NullBuilder_Throws() =>
        Assert.Throws<ArgumentNullException>(() => InvoiceGuardConfiguration.AddInvoiceGuardSettings(null!));

    [Fact]
    public void AddInvoiceGuardSettings_Called_ReturnsSameBuilder()
    {
        var builder = new ConfigurationBuilder();
        Assert.Same(builder, builder.AddInvoiceGuardSettings());
    }

    [Fact]
    public void AddInvoiceGuardSettings_Called_InsertsAtIndexZero()
    {
        var builder = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>());
        var first = builder.Sources[0];
        builder.AddInvoiceGuardSettings();
        Assert.NotSame(first, builder.Sources[0]);
        Assert.Same(first, builder.Sources[1]);
    }

    [Fact]
    public void AddInvoiceGuardSettings_Build_LoadsInvoiceGuardSection()
    {
        var config = new ConfigurationBuilder().AddInvoiceGuardSettings().Build();
        Assert.False(string.IsNullOrEmpty(config["InvoiceGuard:Model"]));
    }

    [Fact]
    public void AddInvoiceGuardSettings_SourceAddedAfter_Overrides()
    {
        var config = new ConfigurationBuilder()
            .AddInvoiceGuardSettings()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["InvoiceGuard:Model"] = "override-after" })
            .Build();
        Assert.Equal("override-after", config["InvoiceGuard:Model"]);
    }

    [Fact]
    public void AddInvoiceGuardSettings_SourceAddedBefore_Overrides()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["InvoiceGuard:Model"] = "override-before" })
            .AddInvoiceGuardSettings()
            .Build();
        Assert.Equal("override-before", config["InvoiceGuard:Model"]);
    }

    [Fact]
    public void FileName_IsInvoiceGuardJson() =>
        Assert.Equal("invoiceguard.json", InvoiceGuardConfiguration.FileName);

    [Fact]
    public void InvoiceGuardJson_IsCopiedToOutputFolder() =>
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, InvoiceGuardConfiguration.FileName)));

    [Fact]
    public void AddInvoiceGuardSettings_ShippedConfig_BindsToValidOptions()
    {
        var config = new ConfigurationBuilder().AddInvoiceGuardSettings().Build();
        var options = config.GetSection("InvoiceGuard").Get<InvoiceGuardOptions>()!;

        options.Validate();
        Assert.True(options.MaxDailyModelCalls > 0);
        Assert.True(options.MaxDailyCostUsd >= options.MaxCostPerInvoiceUsd);
    }
}
