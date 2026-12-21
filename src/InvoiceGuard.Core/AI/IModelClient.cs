namespace InvoiceGuard.Core.AI;

/// <summary>
/// The one seam between InvoiceGuard and a model API. The implementations live in <c>InvoiceGuard.Infrastructure</c>
/// (Gemini and Anthropic), picked by config <c>Provider</c>; unit tests use a fake, so they never call the API.
/// Only <see cref="GuardedModelCaller"/> calls it (ARC-3).
/// </summary>
public interface IModelClient
{
    Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken = default);
}
