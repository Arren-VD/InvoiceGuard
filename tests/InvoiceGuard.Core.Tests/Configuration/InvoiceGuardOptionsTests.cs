using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Tests.Fixtures;

namespace InvoiceGuard.Core.Tests.Configuration;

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

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_NonPositiveVerifierMaxTokens_ThrowsNamingVerifierSection(int tokens)
    {
        var o = TestOptions.Valid(); o.Verifier.MaxTokens = tokens;
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("Verifier:MaxTokens", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ultra")]
    public void Validate_UnknownVerifierEffort_ThrowsNamingVerifierSection(string effort)
    {
        var o = TestOptions.Valid(); o.Verifier.Effort = effort;
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("Verifier:Effort", ex.Message);
    }

    [Fact]
    public void Validate_BadExtractorMaxTokens_NamesExtractorSection()
    {
        var o = TestOptions.Valid(); o.Extractor.MaxTokens = 0;
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("Extractor:MaxTokens", ex.Message);
    }

    [Fact]
    public void Validate_BadExtractorEffort_NamesExtractorSection()
    {
        var o = TestOptions.Valid(); o.Extractor.Effort = "ultra";
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("Extractor:Effort", ex.Message);
    }

    [Fact]
    public void Validate_NegativeAmountTolerance_ThrowsNamingAmountTolerance()
    {
        var o = TestOptions.Valid(); o.AmountTolerance = -0.01m;
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("AmountTolerance", ex.Message);
    }

    [Fact]
    public void Validate_ZeroAmountTolerance_DoesNotThrow()
    {
        var o = TestOptions.Valid(); o.AmountTolerance = 0m;
        o.Validate();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_NonPositiveRequestTimeout_ThrowsNamingSetting(int seconds)
    {
        var o = TestOptions.Valid(); o.RequestTimeoutSeconds = seconds;
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("RequestTimeoutSeconds", ex.Message);
    }

    [Fact]
    public void Validate_MaxSecondsBelowRequestTimeout_ThrowsNamingSetting()
    {
        var o = TestOptions.Valid(); o.RequestTimeoutSeconds = 60; o.MaxSecondsPerInvoice = 59;
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("MaxSecondsPerInvoice", ex.Message);
    }

    [Fact]
    public void Validate_MaxSecondsEqualsRequestTimeout_DoesNotThrow()
    {
        var o = TestOptions.Valid(); o.RequestTimeoutSeconds = 60; o.MaxSecondsPerInvoice = 60;
        o.Validate();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-300)]
    public void Validate_NonPositiveMaxSecondsPerInvoice_ThrowsNamingSetting(int seconds)
    {
        var o = TestOptions.Valid(); o.MaxSecondsPerInvoice = seconds;
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("MaxSecondsPerInvoice", ex.Message);
    }

    [Fact]
    public void Valid_TestOptions_UsesSixtyAndThreeHundredSeconds()
    {
        var o = TestOptions.Valid();
        Assert.Equal(60, o.RequestTimeoutSeconds);
        Assert.Equal(300, o.MaxSecondsPerInvoice);
    }

    [Theory]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public void Validate_AllowedProvider_DoesNotThrow(string provider)
    {
        var o = TestOptions.Valid(); o.Provider = provider;
        o.Validate();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Gemini")]
    [InlineData("openai")]
    public void Validate_UnknownProvider_ThrowsNamingProvider(string provider)
    {
        var o = TestOptions.Valid(); o.Provider = provider;
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("Provider", ex.Message);
    }

    [Fact]
    public void AllowedProviders_Always_ContainsExactlyAnthropicGeminiAndOllama()
    {
        Assert.Equal(["anthropic", "gemini", "ollama"], InvoiceGuardOptions.AllowedProviders.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Validate_OllamaProvider_DoesNotThrow()
    {
        var o = TestOptions.Valid(); o.Provider = "ollama";
        o.Validate();
    }

    [Fact]
    public void Validate_DailyCostEqualToInvoiceCap_DoesNotThrow()
    {
        var o = TestOptions.Valid(2m); o.MaxDailyCostUsd = 2m;
        o.Validate();
    }

    [Fact]
    public void Validate_DailyCostBelowInvoiceCap_ThrowsNamingSetting()
    {
        var o = TestOptions.Valid(2m); o.MaxDailyCostUsd = 1.99m;
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("MaxDailyCostUsd", ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Validate_DailyCallsNotPositive_ThrowsNamingSetting(int calls)
    {
        var o = TestOptions.Valid(); o.MaxDailyModelCalls = calls;
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("MaxDailyModelCalls", ex.Message);
    }

    [Fact]
    public void Validate_NoFallback_DoesNotThrow()
    {
        var o = TestOptions.Valid(); o.Fallback = null;
        o.Validate();
    }

    [Theory]
    [InlineData("gemini", "big-model")]
    [InlineData("anthropic", "big-model")]
    [InlineData("ollama", "big-model")]
    public void Validate_FallbackWithPricing_DoesNotThrow(string provider, string model)
    {
        var o = TestOptions.Valid();
        o.Fallback = new FallbackModelSettings { Provider = provider, Model = model };
        o.Validate();
    }

    [Fact]
    public void Validate_FallbackSameProviderAndModel_Throws()
    {
        var o = TestOptions.Valid();
        o.Fallback = new FallbackModelSettings { Provider = o.Provider, Model = o.Model };
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("Fallback", ex.Message);
    }

    [Fact]
    public void Validate_FallbackSameModelOtherProvider_DoesNotThrow()
    {
        var o = TestOptions.Valid();
        o.Fallback = new FallbackModelSettings { Provider = "gemini", Model = o.Model };
        o.Validate();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_FallbackBlankModel_Throws(string model)
    {
        var o = TestOptions.Valid();
        o.Fallback = new FallbackModelSettings { Provider = "gemini", Model = model };
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("Fallback:Model", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Gemini")]
    [InlineData("openai")]
    public void Validate_FallbackUnknownProvider_Throws(string provider)
    {
        var o = TestOptions.Valid();
        o.Fallback = new FallbackModelSettings { Provider = provider, Model = "big-model" };
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("Fallback:Provider", ex.Message);
    }

    [Fact]
    public void Validate_FallbackModelWithoutPricing_ThrowsNamingModel()
    {
        var o = TestOptions.Valid();
        o.Fallback = new FallbackModelSettings { Provider = "gemini", Model = "unpriced" };
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("unpriced", ex.Message);
    }

    [Theory]
    [InlineData("http://localhost:11434")]
    [InlineData("http://127.0.0.1:11434")]
    [InlineData("http://[::1]:11434")]
    [InlineData("https://ollama.example.com")]
    [InlineData("https://10.0.0.5:11434/base")]
    public void Validate_OllamaProviderWithAllowedEndpoint_DoesNotThrow(string endpoint)
    {
        var o = TestOptions.Valid(); o.Provider = "ollama"; o.OllamaEndpoint = endpoint;
        o.Validate();
    }

    [Theory]
    [InlineData("http://ollama.example.com:11434")]
    [InlineData("http://192.168.1.10:11434")]
    [InlineData("ftp://localhost")]
    [InlineData("localhost:11434")]
    [InlineData("/relative")]
    [InlineData("")]
    [InlineData("http://user:pw@localhost:11434")]
    [InlineData("https://user:pw@ollama.example.com")]
    public void Validate_OllamaProviderWithBadEndpoint_ThrowsNamingSetting(string endpoint)
    {
        var o = TestOptions.Valid(); o.Provider = "ollama"; o.OllamaEndpoint = endpoint;
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("OllamaEndpoint", ex.Message);
    }

    [Fact]
    public void Validate_OllamaFallbackWithBadEndpoint_Throws()
    {
        var o = TestOptions.Valid();
        o.Fallback = new FallbackModelSettings { Provider = "ollama", Model = "big-model" };
        o.OllamaEndpoint = "http://example.com";
        var ex = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("OllamaEndpoint", ex.Message);
    }

    [Fact]
    public void Validate_NoOllamaInUse_IgnoresBadEndpoint()
    {
        var o = TestOptions.Valid(); o.OllamaEndpoint = "not a url";
        o.Validate();
    }

    [Fact]
    public void OllamaEndpoint_Default_IsLocalhost11434() =>
        Assert.Equal("http://localhost:11434", new InvoiceGuardOptions().OllamaEndpoint);
}
