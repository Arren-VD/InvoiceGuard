using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Data;
using InvoiceGuard.Core.Extraction;
using InvoiceGuard.Core.Pipeline;
using InvoiceGuard.Core.Tests.Fixtures;
using InvoiceGuard.Core.Verification;
using InvoiceGuard.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceGuard.Infrastructure.Tests;

public class InvoiceGuardServiceCollectionExtensionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ig-di-{Guid.NewGuid():N}");

    public InvoiceGuardServiceCollectionExtensionsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string DbPath(string name = "test.db") => Path.Combine(_dir, name);

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private Dictionary<string, string?> ValidSettings(string? dbPath = null)
    {
        var o = TestOptions.Valid();
        var d = new Dictionary<string, string?>
        {
            ["InvoiceGuard:Provider"] = o.Provider,
            ["InvoiceGuard:Model"] = o.Model,
            ["InvoiceGuard:MaxCostPerInvoiceUsd"] = "1",
            ["InvoiceGuard:MaxDailyCostUsd"] = "1000",
            ["InvoiceGuard:MaxDailyModelCalls"] = "1000",
            ["InvoiceGuard:RequestTimeoutSeconds"] = "60",
            ["InvoiceGuard:MaxSecondsPerInvoice"] = "300",
            ["InvoiceGuard:Extractor:MaxTokens"] = "4096",
            ["InvoiceGuard:Extractor:Effort"] = "medium",
            ["InvoiceGuard:Verifier:MaxTokens"] = "4096",
            ["InvoiceGuard:Verifier:Effort"] = "medium",
            ["InvoiceGuard:AmountTolerance"] = "0.01",
            [$"InvoiceGuard:Pricing:{o.Model}:InputPerMTok"] = "3",
            [$"InvoiceGuard:Pricing:{o.Model}:OutputPerMTok"] = "15",
            [$"InvoiceGuard:Pricing:{o.Model}:CacheWritePerMTok"] = "3.75",
            [$"InvoiceGuard:Pricing:{o.Model}:CacheReadPerMTok"] = "0.3",
        };
        if (dbPath is not null) d["InvoiceGuard:DatabasePath"] = dbPath;
        return d;
    }

    private static ServiceProvider Build(IServiceCollection services) => services.BuildServiceProvider();

    [Fact]
    public void AddInvoiceGuard_NullServices_Throws() =>
        Assert.Throws<ArgumentNullException>(() =>
            InvoiceGuardServiceCollectionExtensions.AddInvoiceGuard(null!, Config([])));

    [Fact]
    public void AddInvoiceGuard_NullConfiguration_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddInvoiceGuard(null!));

    [Fact]
    public void AddInvoiceGuard_EmptyConfiguration_DoesNotThrow() =>
        new ServiceCollection().AddInvoiceGuard(Config([]));

    [Fact]
    public void AddInvoiceGuard_Called_ReturnsSameCollection()
    {
        var services = new ServiceCollection();
        Assert.Same(services, services.AddInvoiceGuard(Config([])));
    }

    [Theory]
    [InlineData(typeof(TimeProvider))]
    [InlineData(typeof(InvoiceGuardOptions))]
    [InlineData(typeof(IModelClient))]
    [InlineData(typeof(SqlitePoDatabase))]
    [InlineData(typeof(IPoDatabase))]
    [InlineData(typeof(IAuditLog))]
    [InlineData(typeof(IAuditQueries))]
    [InlineData(typeof(GuardedModelCaller))]
    [InlineData(typeof(InvoiceExtractor))]
    [InlineData(typeof(InvoiceVerifier))]
    [InlineData(typeof(InvoicePipeline))]
    public void AddInvoiceGuard_Called_RegistersSingleton(Type serviceType)
    {
        var services = new ServiceCollection().AddInvoiceGuard(Config([]));
        var descriptor = Assert.Single(services, d => d.ServiceType == serviceType);
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
    }

    [Fact]
    public void AddInvoiceGuard_TimeProviderAlreadyRegistered_KeepsExisting()
    {
        var fake = new FakeTime();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(fake);
        services.AddInvoiceGuard(Config([]));
        using var provider = Build(services);
        Assert.Same(fake, provider.GetRequiredService<TimeProvider>());
    }

    [Fact]
    public void AddInvoiceGuard_NoTimeProviderRegistered_UsesSystem()
    {
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(Config([])));
        Assert.Same(TimeProvider.System, provider.GetRequiredService<TimeProvider>());
    }

    [Fact]
    public void Resolve_MissingSection_ThrowsNamingSection()
    {
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(Config([])));
        var ex = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<InvoiceGuardOptions>());
        Assert.Contains("InvoiceGuard", ex.Message);
    }

    [Fact]
    public void Resolve_InvalidOptions_ThrowsInvalidOperation()
    {
        var settings = ValidSettings();
        settings["InvoiceGuard:MaxCostPerInvoiceUsd"] = "0";
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(Config(settings)));
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<InvoiceGuardOptions>());
    }

    [Fact]
    public void Resolve_ValidOptions_BindsValues()
    {
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(Config(ValidSettings())));
        var options = provider.GetRequiredService<InvoiceGuardOptions>();
        Assert.Equal(TestOptions.Model, options.Model);
        Assert.Equal(0.01m, options.AmountTolerance);
        Assert.Equal(3m, options.Pricing[TestOptions.Model].InputPerMTok);
    }

    [Fact]
    public void Resolve_ValidOptions_ReturnsSameInstance()
    {
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(Config(ValidSettings())));
        Assert.Same(provider.GetRequiredService<InvoiceGuardOptions>(), provider.GetRequiredService<InvoiceGuardOptions>());
    }

    [Fact]
    public void Resolve_PoDatabaseWithoutModelSettings_DoesNotThrow()
    {
        var path = DbPath();
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(
            Config(new() { ["InvoiceGuard:DatabasePath"] = path })));
        Assert.NotNull(provider.GetRequiredService<SqlitePoDatabase>());
    }

    [Fact]
    public void Resolve_IPoDatabase_IsSameInstanceAsSqlitePoDatabase()
    {
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(
            Config(new() { ["InvoiceGuard:DatabasePath"] = DbPath() })));
        Assert.Same(provider.GetRequiredService<SqlitePoDatabase>(), provider.GetRequiredService<IPoDatabase>());
    }

    [Fact]
    public void Resolve_PoDatabase_CreatesFileAtConfiguredPath()
    {
        var path = DbPath("configured.db");
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(
            Config(new() { ["InvoiceGuard:DatabasePath"] = path })));
        _ = provider.GetRequiredService<SqlitePoDatabase>();
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Resolve_PoDatabaseWithSemicolonInPath_TreatsItAsFileName()
    {
        var path = DbPath("a;Mode=ReadOnly.db");
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(
            Config(new() { ["InvoiceGuard:DatabasePath"] = path })));
        _ = provider.GetRequiredService<SqlitePoDatabase>();
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Resolve_AuditLog_UsesConfiguredPath()
    {
        var path = DbPath("audit.db");
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(
            Config(new() { ["InvoiceGuard:DatabasePath"] = path })));
        _ = provider.GetRequiredService<IAuditLog>();
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Resolve_AuditLogAndAuditQueries_AreTheSameSqliteAuditLogInstance()
    {
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(
            Config(new() { ["InvoiceGuard:DatabasePath"] = DbPath("same.db") })));

        var log = provider.GetRequiredService<IAuditLog>();
        var queries = provider.GetRequiredService<IAuditQueries>();

        Assert.Same(log, queries);
        Assert.IsType<SqliteAuditLog>(log);
    }

    // The default path is relative to the working directory, so it is checked on the connection string instead of
    // by changing the process-wide working directory, which would race with tests in other classes (TST-8).
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ConnectionString_NoDatabasePath_UsesDefaultFile(string? databasePath)
    {
        var builder = new SqliteConnectionStringBuilder(
            InvoiceGuardServiceCollectionExtensions.ConnectionString(databasePath));
        Assert.Equal("invoiceguard.db", builder.DataSource);
    }

    private sealed class FakeTime : TimeProvider;

    [Fact]
    public void Resolve_FallbackConfigured_BuildsGuardedModelCaller()
    {
        var settings = ValidSettings();
        settings["InvoiceGuard:Provider"] = "ollama";
        settings["InvoiceGuard:Fallback:Provider"] = "ollama";
        settings["InvoiceGuard:Fallback:Model"] = "big-model";
        settings["InvoiceGuard:Pricing:big-model:InputPerMTok"] = "0";
        settings["InvoiceGuard:Pricing:big-model:OutputPerMTok"] = "0";
        settings["InvoiceGuard:Pricing:big-model:CacheWritePerMTok"] = "0";
        settings["InvoiceGuard:Pricing:big-model:CacheReadPerMTok"] = "0";
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(Config(settings)));

        Assert.NotNull(provider.GetRequiredService<GuardedModelCaller>());
        Assert.Equal("big-model", provider.GetRequiredService<InvoiceGuardOptions>().Fallback!.Model);
    }

    [Fact]
    public void Resolve_FallbackModelWithoutPricing_ThrowsInvalidOperation()
    {
        var settings = ValidSettings();
        settings["InvoiceGuard:Fallback:Provider"] = "gemini";
        settings["InvoiceGuard:Fallback:Model"] = "unpriced";
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(Config(settings)));

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<InvoiceGuardOptions>());
    }

    [Fact]
    public void Resolve_DailyLimits_AreBound()
    {
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(Config(ValidSettings())));
        var options = provider.GetRequiredService<InvoiceGuardOptions>();

        Assert.Equal(1000m, options.MaxDailyCostUsd);
        Assert.Equal(1000, options.MaxDailyModelCalls);
    }

    [Fact]
    public void Resolve_DailyCostBelowInvoiceCap_ThrowsInvalidOperation()
    {
        var settings = ValidSettings();
        settings["InvoiceGuard:MaxDailyCostUsd"] = "0.5";
        using var provider = Build(new ServiceCollection().AddInvoiceGuard(Config(settings)));

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<InvoiceGuardOptions>());
    }
}
