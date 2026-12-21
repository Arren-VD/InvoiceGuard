using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Core.Tests.Fixtures;

namespace InvoiceGuard.Core.Tests.Retrieval;

public class KnowledgeIngesterTests
{
    private readonly InMemoryAuditLog _audit = new();
    private readonly InMemoryKnowledgeIndex _index = new();
    private readonly InvoiceGuardOptions _options = TestOptions.ValidWithRetrieval();

    private static KnowledgeDocument Doc(string id = "doc-1", string text = "## A\nOne.\n\n## B\nTwo.\n\n## C\nThree.") =>
        new(id, "Title", KnowledgeKind.Policy, null, null, null, text);

    private KnowledgeIngester Ingester(FakeEmbeddingClient client) =>
        new(_index, new GuardedModelCaller(FakeModelClient.ReturningText("{}"), _audit, _options, null, null, client), _options);

    private static InvoiceRun Run(decimal cap = 1m) => new("run", cap);

    [Fact]
    public void Constructor_NoRetrievalConfig_Throws() =>
        Assert.Throws<InvalidOperationException>(() => new KnowledgeIngester(_index,
            new GuardedModelCaller(FakeModelClient.ReturningText("{}"), _audit, TestOptions.Valid()), TestOptions.Valid()));

    [Fact]
    public async Task IngestAsync_NewDocument_IsAddedEmbeddedInBatchesAndStored()
    {
        var client = new FakeEmbeddingClient();

        var report = await Ingester(client).IngestAsync(Run(), [Doc()]);

        Assert.Equal(1, report.Added);
        Assert.Equal(3, report.Clauses);
        Assert.True(report.Succeeded);
        Assert.Equal([2, 1], client.Requests.Select(r => r.Texts.Count));
        Assert.All(client.Requests, r =>
        {
            Assert.Equal(EmbeddingPurpose.Document, r.Purpose);
            Assert.Equal(TestOptions.EmbeddingModel, r.Model);
            Assert.Equal(TestOptions.EmbeddingDimensions, r.Dimensions);
        });
        var replaced = Assert.Single(_index.Replaced);
        Assert.Equal(("doc-1", TestOptions.EmbeddingModel, 3), (replaced.DocumentId, replaced.Model, replaced.ClauseCount));
        Assert.Equal(2, _audit.Entries.Count);
    }

    [Fact]
    public async Task IngestAsync_EmbedsSearchTextOfEachClause()
    {
        var client = new FakeEmbeddingClient();

        await Ingester(client).IngestAsync(Run(), [Doc(text: "## Payment\nPay in 30 days.")]);

        var text = Assert.Single(client.Requests.Single().Texts);
        Assert.Contains("Title", text);
        Assert.Contains("Payment", text);
        Assert.Contains("Pay in 30 days.", text);
    }

    [Fact]
    public async Task IngestAsync_UnchangedFingerprint_IsSkippedWithNoEmbeddingCall()
    {
        var client = new FakeEmbeddingClient();
        var ingester = Ingester(client);
        await ingester.IngestAsync(Run(), [Doc()]);
        client.Requests.Clear();

        var report = await ingester.IngestAsync(Run(), [Doc()]);

        Assert.Equal(1, report.Unchanged);
        Assert.Equal(0, report.Added + report.Updated);
        Assert.Empty(client.Requests);
    }

    [Fact]
    public async Task IngestAsync_ChangedText_IsUpdated()
    {
        var ingester = Ingester(new FakeEmbeddingClient());
        await ingester.IngestAsync(Run(), [Doc()]);

        var report = await ingester.IngestAsync(Run(), [Doc(text: "## A\nChanged.")]);

        Assert.Equal(1, report.Updated);
        Assert.Equal(1, report.Clauses);
    }

    [Theory]
    [InlineData("model")]
    [InlineData("dims")]
    [InlineData("chars")]
    public async Task IngestAsync_ChangedSetting_ReEmbedsUnchangedDocument(string setting)
    {
        await Ingester(new FakeEmbeddingClient()).IngestAsync(Run(), [Doc()]);
        switch (setting)
        {
            case "model":
                _options.Retrieval!.EmbeddingModel = "other-embed";
                _options.Pricing["other-embed"] = new ModelPricing { InputPerMTok = 1m };
                break;
            case "dims": _options.Retrieval!.EmbeddingDimensions = 8; break;
            default: _options.Retrieval!.MaxClauseChars = 500; break;
        }

        var report = await Ingester(new FakeEmbeddingClient()).IngestAsync(Run(), [Doc()]);

        Assert.Equal(1, report.Updated);
        Assert.Equal(0, report.Unchanged);
    }

    [Fact]
    public async Task IngestAsync_DocumentMissingFromInput_IsRemoved()
    {
        var ingester = Ingester(new FakeEmbeddingClient());
        await ingester.IngestAsync(Run(), [Doc("doc-1"), Doc("doc-2")]);

        var report = await ingester.IngestAsync(Run(), [Doc("doc-1")]);

        Assert.Equal(1, report.Removed);
        Assert.Equal(["doc-2"], _index.Removed);
        Assert.DoesNotContain("doc-2", _index.Fingerprints.Keys);
    }

    [Fact]
    public async Task IngestAsync_DuplicateIds_ThrowsArgumentException()
    {
        var ingester = Ingester(new FakeEmbeddingClient());

        await Assert.ThrowsAsync<ArgumentException>(() => ingester.IngestAsync(Run(), [Doc("same"), Doc("same")]));
    }

    [Fact]
    public async Task IngestAsync_EmbeddingFails_KeepsOldVersionReportsErrorAndContinues()
    {
        var good = new FakeEmbeddingClient();
        await Ingester(good).IngestAsync(Run(), [Doc("doc-1")]);
        var oldFingerprint = _index.Fingerprints["doc-1"];
        var failing = new FakeEmbeddingClient(r => r.Texts.Any(t => t.Contains("Changed", StringComparison.Ordinal))
            ? throw new ModelApiException(ModelErrorKind.Other, "boom", "raw")
            : FakeEmbeddingClient.Default(r));

        var report = await Ingester(failing).IngestAsync(Run(),
            [Doc("doc-1", "## A\nChanged."), Doc("doc-2", "## A\nFine.")]);

        Assert.False(report.Succeeded);
        Assert.Contains(report.Errors, e => e.StartsWith("doc-1:", StringComparison.Ordinal));
        Assert.Equal(oldFingerprint, _index.Fingerprints["doc-1"]);
        Assert.Equal(1, report.Added);
        Assert.Contains("doc-2", _index.Fingerprints.Keys);
    }

    [Fact]
    public async Task IngestAsync_FailedDocumentNotInInput_StillRemovesStaleOnes()
    {
        var ingester = Ingester(new FakeEmbeddingClient());
        await ingester.IngestAsync(Run(), [Doc("doc-1"), Doc("doc-2")]);

        var report = await ingester.IngestAsync(Run(), [Doc("doc-1")]);

        Assert.Equal(1, report.Removed);
    }

    [Fact]
    public async Task IngestAsync_CostCapReached_StopsTheRun()
    {
        var client = new FakeEmbeddingClient();
        var run = Run(0.000001m);

        // each call costs 100 tokens * 0.15 / 1e6 = 0.000015, over the cap after the first call
        var report = await Ingester(client).IngestAsync(run, [Doc("doc-1"), Doc("doc-2")]);

        Assert.False(report.Succeeded);
        Assert.Equal(0, report.Added);
        Assert.Single(client.Requests);
        Assert.Single(report.Errors);
    }

    [Fact]
    public async Task IngestAsync_DailyLimitReached_StopsTheRun()
    {
        _options.MaxDailyModelCalls = 1;
        var client = new FakeEmbeddingClient();

        var report = await Ingester(client).IngestAsync(Run(), [Doc("doc-1", "## A\nx."), Doc("doc-2", "## A\ny.")]);

        Assert.Equal(1, report.Added);
        Assert.Single(client.Requests);
        Assert.Single(report.Errors);
        Assert.DoesNotContain("doc-2", _index.Fingerprints.Keys);
    }

    [Fact]
    public async Task IngestAsync_AuditWriteFails_DocumentIsNotStored()
    {
        var caller = new GuardedModelCaller(FakeModelClient.ReturningText("{}"), new ThrowingAuditLog(new IOException("disk full")), _options, null, null,
            new FakeEmbeddingClient());

        var report = await new KnowledgeIngester(_index, caller, _options).IngestAsync(Run(), [Doc()]);

        Assert.Empty(_index.Replaced);
        Assert.False(report.Succeeded);
    }

    [Fact]
    public async Task IngestAsync_CostUnknown_DocumentIsNotStored()
    {
        // The embedding model's price is removed after validation: cost estimation falls back to the highest rates, so
        // make pricing empty to force a cost error.
        _options.Pricing.Clear();
        var client = new FakeEmbeddingClient();

        var report = await Ingester(client).IngestAsync(Run(), [Doc("doc-1", "## A\nx."), Doc("doc-2", "## A\ny.")]);

        Assert.Empty(_index.Replaced);
        Assert.Single(client.Requests);
        Assert.False(report.Succeeded);
    }

    [Fact]
    public async Task IngestAsync_EmptyInputAndEmptyIndex_ReportsNothing()
    {
        var report = await Ingester(new FakeEmbeddingClient()).IngestAsync(Run(), []);

        Assert.Equal(new IngestionReport(0, 0, 0, 0, 0, []).Added, report.Added);
        Assert.True(report.Succeeded);
    }
}
