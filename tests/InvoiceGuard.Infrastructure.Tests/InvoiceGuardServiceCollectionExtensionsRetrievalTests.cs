using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Contracts;
using InvoiceGuard.Core.Pipeline;
using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Core.Tests.Fixtures;
using InvoiceGuard.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceGuard.Infrastructure.Tests;

public class InvoiceGuardServiceCollectionExtensionsRetrievalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ig-di-retrieval-{Guid.NewGuid():N}");

    public InvoiceGuardServiceCollectionExtensionsRetrievalTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private Dictionary<string, string?> Settings(bool retrieval)
    {
        var o = TestOptions.Valid();
        var d = new Dictionary<string, string?>
        {
            ["InvoiceGuard:DatabasePath"] = Path.Combine(_dir, "test.db"),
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
        if (retrieval)
        {
            d[$"InvoiceGuard:Pricing:{TestOptions.EmbeddingModel}:InputPerMTok"] = "0.15";
            d["InvoiceGuard:Retrieval:EmbeddingProvider"] = "gemini";
            d["InvoiceGuard:Retrieval:EmbeddingModel"] = TestOptions.EmbeddingModel;
            d["InvoiceGuard:Retrieval:EmbeddingDimensions"] = "4";
            d["InvoiceGuard:Retrieval:EmbeddingBatchSize"] = "10";
            d["InvoiceGuard:Retrieval:MaxClauseChars"] = "1000";
            d["InvoiceGuard:Retrieval:KeywordCandidates"] = "5";
            d["InvoiceGuard:Retrieval:VectorCandidates"] = "5";
            d["InvoiceGuard:Retrieval:FusedCandidates"] = "6";
            d["InvoiceGuard:Retrieval:ClausesForCheck"] = "3";
            d["InvoiceGuard:Retrieval:Rerank"] = "false";
            d["InvoiceGuard:Retrieval:ContractChecker:MaxTokens"] = "2048";
            d["InvoiceGuard:Retrieval:ContractChecker:Effort"] = "medium";
        }
        return d;
    }

    private static ServiceProvider Build(Dictionary<string, string?> settings) =>
        new ServiceCollection()
            .AddInvoiceGuard(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
            .BuildServiceProvider();

    [Theory]
    [InlineData(typeof(IKnowledgeIndex))]
    [InlineData(typeof(SqliteKnowledgeIndex))]
    [InlineData(typeof(ClauseRetriever))]
    [InlineData(typeof(ClauseReranker))]
    [InlineData(typeof(ContractTermsChecker))]
    [InlineData(typeof(KnowledgeIngester))]
    public void AddInvoiceGuard_Called_RegistersRetrievalServicesAsSingletons(Type serviceType)
    {
        var services = new ServiceCollection().AddInvoiceGuard(new ConfigurationBuilder().Build());

        var descriptor = Assert.Single(services, d => d.ServiceType == serviceType);
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
    }

    [Fact]
    public void Resolve_KnowledgeIndex_IsTheSqliteIndexInTheConfiguredDatabase()
    {
        using var provider = Build(Settings(retrieval: false));

        Assert.Same(provider.GetRequiredService<SqliteKnowledgeIndex>(), provider.GetRequiredService<IKnowledgeIndex>());
        Assert.True(File.Exists(Path.Combine(_dir, "test.db")));
    }

    [Fact]
    public void Resolve_PipelineWithoutRetrieval_BuildsWithoutAContractChecker()
    {
        using var provider = Build(Settings(retrieval: false));

        Assert.NotNull(provider.GetRequiredService<InvoicePipeline>());
    }

    [Fact]
    public void Resolve_ContractCheckerWithoutRetrieval_ThrowsInvalidOperation()
    {
        using var provider = Build(Settings(retrieval: false));

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ContractTermsChecker>());
    }

    [Fact]
    public void Resolve_OptionsWithRetrieval_BindsTheSection()
    {
        using var provider = Build(Settings(retrieval: true));

        var retrieval = provider.GetRequiredService<InvoiceGuardOptions>().Retrieval;

        Assert.NotNull(retrieval);
        Assert.Equal(TestOptions.EmbeddingModel, retrieval.EmbeddingModel);
        Assert.Equal(10, retrieval.EmbeddingBatchSize);
        Assert.False(retrieval.Rerank);
    }

    [Fact]
    public void Resolve_RetrievalWithoutEmbeddingPricing_ThrowsInvalidOperation()
    {
        var settings = Settings(retrieval: true);
        settings.Remove($"InvoiceGuard:Pricing:{TestOptions.EmbeddingModel}:InputPerMTok");
        using var provider = Build(settings);

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<InvoiceGuardOptions>());
    }

    // Building the Gemini embedding client needs GEMINI_API_KEY, and the process environment is shared by all tests (TST-8),
    // so this test accepts either outcome: the pipeline with its contract checker, or the clear startup error.
    [Fact]
    public void Resolve_PipelineWithRetrieval_BuildsOrFailsWithTheKeyHint()
    {
        using var provider = Build(Settings(retrieval: true));

        try
        {
            Assert.NotNull(provider.GetRequiredService<InvoicePipeline>());
        }
        catch (InvalidOperationException ex)
        {
            Assert.Contains("GEMINI_API_KEY", ex.Message);
        }
    }
}
