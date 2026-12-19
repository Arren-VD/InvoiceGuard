namespace InvoiceGuard.Core.AI;

/// <summary>What kind of failure a model API reported, so callers can say something useful about it.</summary>
public enum ModelErrorKind
{
    /// <summary>A usage quota (such as a free tier's requests per day) is used up. Retrying soon won't help.</summary>
    QuotaExhausted,
    /// <summary>Too many requests in a short window. Waiting a little helps.</summary>
    RateLimited,
    /// <summary>The provider is overloaded or failing (5xx, "high demand").</summary>
    Overloaded,
    /// <summary>The key is missing, invalid or lacks access.</summary>
    Unauthorized,
    /// <summary>The provider rejected the request itself (4xx), for example an unknown model id.</summary>
    BadRequest,
    Other,
}

/// <summary>
/// A model API failure in provider-neutral terms. Each client translates its SDK's errors into this, so no SDK
/// type leaks out of its client (ARC-2). <see cref="Exception.Message"/> is short and fit to show a user;
/// <see cref="Detail"/> holds the provider's raw message for the audit log.
/// </summary>
public sealed class ModelApiException(
    ModelErrorKind kind, string message, string detail, TimeSpan? retryAfter = null, Exception? innerException = null)
    : Exception(message, innerException)
{
    public ModelErrorKind Kind { get; } = kind;
    public string Detail { get; } = detail;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
