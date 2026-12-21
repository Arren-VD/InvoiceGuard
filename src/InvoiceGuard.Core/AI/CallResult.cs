namespace InvoiceGuard.Core.AI;

/// <summary>How a call through <see cref="GuardedModelCaller"/> ended.</summary>
public enum CallStatus
{
    /// <summary>The model returned a complete answer.</summary>
    Completed,
    /// <summary>The invoice had already reached its cost cap, so no call was made.</summary>
    SkippedCostCap,
    /// <summary>
    /// Today's model calls reached a daily limit (config <c>MaxDailyModelCalls</c> or <c>MaxDailyCostUsd</c>), or
    /// today's usage could not be read, so no call was made.
    /// </summary>
    SkippedDailyLimit,
    /// <summary>The model declined the request (stop reason "refusal").</summary>
    Refused,
    /// <summary>The answer was cut off by max_tokens.</summary>
    Truncated,
    /// <summary>The API call failed after the SDK's own retries (and the fallback model's, if one is set).</summary>
    ApiError,
    /// <summary>
    /// The model answered, but its audit row could not be written. Fails closed: the response is kept on the
    /// result (it was paid for), but the invoice must be escalated because the call is not on record.
    /// </summary>
    AuditFailed,
    /// <summary>
    /// The model answered, but the call's cost could not be estimated (for example a pricing error). Fails
    /// closed like <see cref="AuditFailed"/>: the response is kept, the audit row is still written, the invoice
    /// must be escalated, and the run makes no further calls because its spend is unknown.
    /// </summary>
    CostUnknown,
}

/// <summary>What one guarded call returned. <see cref="Error"/> is a short message for people; null when completed.</summary>
public sealed record CallResult(CallStatus Status, ModelResponse? Response, string? Error);

/// <summary>
/// What a structured-output call returned: the last call made, and its answer parsed into <typeparamref name="T"/>.
/// <see cref="Value"/> is null when the call didn't answer or its answer was invalid; <see cref="InvalidOutput"/>
/// then says what was wrong with the answer (null when the call itself failed).
/// </summary>
/// <param name="Retried">True if the first answer was invalid and the model was asked once more.</param>
public sealed record StructuredCallResult<T>(CallResult Call, T? Value, string? InvalidOutput, bool Retried)
    where T : class;

/// <summary>A second model that takes over when the main one is out of quota, rate-limited or overloaded.</summary>
public sealed record ModelFallback(IModelClient Client, string Model);

/// <summary>
/// What an embedding call through <see cref="GuardedModelCaller"/> returned. <see cref="Vectors"/> is null when the
/// call didn't answer or its answer was unusable; <see cref="InvalidOutput"/> then says what was wrong with the answer
/// (null when the call itself failed, see <see cref="CallResult.Error"/>).
/// </summary>
public sealed record EmbeddingCallResult(CallResult Call, IReadOnlyList<float[]>? Vectors, string? InvalidOutput)
{
    /// <summary>Why there are no vectors, for people; null when there are.</summary>
    public string? Error => Vectors is not null ? null : InvalidOutput ?? Call.Error ?? "The embedding call failed.";
}
