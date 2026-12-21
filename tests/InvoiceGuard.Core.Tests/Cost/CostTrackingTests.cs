using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Tests.Fixtures;

namespace InvoiceGuard.Core.Tests.Cost;

public class CostTrackingTests
{
    private static readonly IReadOnlyDictionary<string, ModelPricing> Pricing = TestOptions.Valid().Pricing;

    [Fact]
    public void IsOverCap_SpentBelowCap_IsFalse()
    {
        var run = new InvoiceRun("r", 1m);
        run.AddCost(0.99m);
        Assert.False(run.IsOverCap);
    }

    [Fact]
    public void IsOverCap_SpentEqualsCap_IsTrue()
    {
        var run = new InvoiceRun("r", 1m);
        run.AddCost(1m);
        Assert.True(run.IsOverCap);
    }

    [Fact]
    public void IsOverCap_SpentAboveCap_IsTrue()
    {
        var run = new InvoiceRun("r", 1m);
        run.AddCost(1.5m);
        Assert.True(run.IsOverCap);
    }

    [Fact]
    public void IsCostUnknown_NewRun_IsFalse() => Assert.False(new InvoiceRun("r", 1m).IsCostUnknown);

    [Fact]
    public void IsOverCap_CostUnknownWithZeroSpent_IsTrue()
    {
        var run = new InvoiceRun("r", 1m);
        run.MarkCostUnknown();
        Assert.True(run.IsCostUnknown);
        Assert.True(run.IsOverCap);
        Assert.Equal(0m, run.SpentUsd);
    }

    [Fact]
    public void MarkCostUnknown_CalledTwice_StaysUnknown()
    {
        var run = new InvoiceRun("r", 1m);
        run.MarkCostUnknown();
        run.MarkCostUnknown();
        Assert.True(run.IsCostUnknown);
    }

    [Fact]
    public void AddCost_AfterMarkCostUnknown_StillAccumulates()
    {
        var run = new InvoiceRun("r", 1m);
        run.MarkCostUnknown();
        run.AddCost(0.25m);
        Assert.Equal(0.25m, run.SpentUsd);
    }

    [Fact]
    public void AddCost_Negative_Throws()
    {
        var run = new InvoiceRun("r", 1m);
        Assert.Throws<ArgumentOutOfRangeException>(() => run.AddCost(-0.01m));
    }

    [Fact]
    public void AddCost_MultipleCalls_Accumulates()
    {
        var run = new InvoiceRun("r", 10m);
        run.AddCost(0.1m);
        run.AddCost(0.2m);
        Assert.Equal(0.3m, run.SpentUsd);
    }

    [Fact]
    public void Start_UsesCapFromOptionsAndUniqueRunIds()
    {
        var o = TestOptions.Valid(2.5m);
        var a = InvoiceRun.Start(o);
        var b = InvoiceRun.Start(o);
        Assert.Equal(2.5m, a.MaxCostUsd);
        Assert.NotEqual(a.RunId, b.RunId);
    }

    [Fact]
    public void Start_UsesMaxSecondsPerInvoiceAsTimeLimit()
    {
        var o = TestOptions.Valid();
        o.MaxSecondsPerInvoice = 90;
        Assert.Equal(TimeSpan.FromSeconds(90), InvoiceRun.Start(o).TimeLimit);
    }

    [Fact]
    public void TimeLimit_NotGiven_IsNull() => Assert.Null(new InvoiceRun("r", 1m).TimeLimit);

    [Fact]
    public void TimeLimit_Given_IsKept()
    {
        var run = new InvoiceRun("r", 1m, TimeSpan.FromMilliseconds(250));
        Assert.Equal(TimeSpan.FromMilliseconds(250), run.TimeLimit);
    }

    [Fact]
    public void EstimateUsd_KnownModel_SumsAllFourKinds()
    {
        var usage = new TokenUsage(1_000_000, 2_000_000, 1_000_000, 1_000_000);
        Assert.Equal(37.05m, CostCalculator.EstimateUsd("test-model", usage, Pricing));
    }

    [Fact]
    public void EstimateUsd_SmallUsage_IsExactDecimal()
    {
        var usage = new TokenUsage(1234, 567, 0, 0);
        Assert.Equal(0.012207m, CostCalculator.EstimateUsd("test-model", usage, Pricing));
    }

    [Fact]
    public void EstimateUsd_ZeroUsage_IsZero() =>
        Assert.Equal(0m, CostCalculator.EstimateUsd("test-model", new TokenUsage(0, 0, 0, 0), Pricing));

    [Fact]
    public void EstimateUsd_ModelCaseDiffers_UsesConfiguredPrice()
    {
        var usage = new TokenUsage(1_000_000, 0, 0, 0);
        Assert.Equal(3m, CostCalculator.EstimateUsd("TEST-MODEL", usage, Pricing));
    }

    [Fact]
    public void EstimateUsd_UnknownModel_UsesHighestRateOfEachKind()
    {
        var pricing = new Dictionary<string, ModelPricing>
        {
            ["a"] = new() { InputPerMTok = 10, OutputPerMTok = 1, CacheWritePerMTok = 1, CacheReadPerMTok = 7 },
            ["b"] = new() { InputPerMTok = 2, OutputPerMTok = 20, CacheWritePerMTok = 5, CacheReadPerMTok = 1 },
        };
        var usage = new TokenUsage(1_000_000, 1_000_000, 1_000_000, 1_000_000);
        Assert.Equal(10m + 20m + 5m + 7m, CostCalculator.EstimateUsd("fallback", usage, pricing));
    }

    [Fact]
    public void EstimateUsd_EmptyPricing_Throws() =>
        Assert.Throws<InvalidOperationException>(() =>
            CostCalculator.EstimateUsd("x", new TokenUsage(1, 1, 1, 1), new Dictionary<string, ModelPricing>()));
}
