namespace InvoiceGuard.Core.Configuration;

/// <summary>USD per million tokens for one model, used to estimate what each call cost.</summary>
public sealed class ModelPricing
{
    public decimal InputPerMTok { get; set; }
    public decimal OutputPerMTok { get; set; }
    public decimal CacheWritePerMTok { get; set; }
    public decimal CacheReadPerMTok { get; set; }
}
