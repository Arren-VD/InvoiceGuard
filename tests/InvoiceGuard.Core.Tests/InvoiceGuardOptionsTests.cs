using InvoiceGuard.Core.Tests.Fixtures;

namespace InvoiceGuard.Core.Tests;

public class InvoiceGuardOptionsTests
{
    [Fact]
    public void Validate_ValidOptions_DoesNotThrow() => TestOptions.Valid().Validate();

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_EmptyModel_Throws(string model)
    {
        var o = TestOptions.Valid(); o.Model = model;
        Assert.Throws<InvalidOperationException>(o.Validate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_NonPositiveCostCap_Throws(int cap)
    {
        var o = TestOptions.Valid(); o.MaxCostPerInvoiceUsd = cap;
        Assert.Throws<InvalidOperationException>(o.Validate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Validate_NonPositiveMaxTokens_Throws(int tokens)
    {
        var o = TestOptions.Valid(); o.Extractor.MaxTokens = tokens;
        Assert.Throws<InvalidOperationException>(o.Validate);
    }

    [Theory]
    [InlineData("")]
    [InlineData("LOW")]
    [InlineData("ultra")]
    public void Validate_UnknownEffort_Throws(string effort)
    {
        var o = TestOptions.Valid(); o.Extractor.Effort = effort;
        Assert.Throws<InvalidOperationException>(o.Validate);
    }

    [Theory]
    [InlineData("low")]
    [InlineData("medium")]
    [InlineData("high")]
    [InlineData("xhigh")]
    [InlineData("max")]
    public void Validate_AllowedEffort_DoesNotThrow(string effort)
    {
        var o = TestOptions.Valid(); o.Extractor.Effort = effort;
        o.Validate();
    }

    [Fact]
    public void Validate_NoPricingForModel_Throws()
    {
        var o = TestOptions.Valid(); o.Model = "other-model";
        Assert.Throws<InvalidOperationException>(o.Validate);
    }

    [Theory]
    [InlineData(-1, 0, 0, 0)]
    [InlineData(0, -1, 0, 0)]
    [InlineData(0, 0, -1, 0)]
    [InlineData(0, 0, 0, -0.01)]
    public void Validate_NegativePriceOnConfiguredModel_ThrowsNamingPricingEntry(double input, double output, double write, double read)
    {
        var o = TestOptions.Valid();
        o.Pricing[TestOptions.Model] = new ModelPricing
        {
            InputPerMTok = (decimal)input,
            OutputPerMTok = (decimal)output,
            CacheWritePerMTok = (decimal)write,
            CacheReadPerMTok = (decimal)read,
        };
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("Pricing:test-model", ex.Message);
    }

    [Fact]
    public void Validate_NegativePriceOnOtherModel_ThrowsNamingThatModel()
    {
        var o = TestOptions.Valid();
        o.Pricing["big-model"] = new ModelPricing { InputPerMTok = -5m };
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("Pricing:big-model", ex.Message);
    }

    [Fact]
    public void Validate_NullPricingEntry_ThrowsNamingEntry()
    {
        var o = TestOptions.Valid();
        o.Pricing["big-model"] = null!;
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("Pricing:big-model", ex.Message);
    }

    [Fact]
    public void Validate_NullPricingEntryForConfiguredModel_Throws()
    {
        var o = TestOptions.Valid();
        o.Pricing[TestOptions.Model] = null!;
        Assert.Throws<InvalidOperationException>(o.Validate);
    }

    [Fact]
    public void Validate_ZeroPrices_DoesNotThrow()
    {
        var o = TestOptions.Valid();
        o.Pricing[TestOptions.Model] = new ModelPricing();
        o.Validate();
    }

    [Fact]
    public void Validate_PricingKeyDifferentCase_DoesNotThrow()
    {
        var o = TestOptions.Valid(); o.Model = "TEST-MODEL";
        o.Validate();
    }
}
