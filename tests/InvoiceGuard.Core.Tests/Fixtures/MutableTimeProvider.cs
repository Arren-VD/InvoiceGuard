namespace InvoiceGuard.Core.Tests.Fixtures;

/// <summary>A clock the test sets and advances by hand. Never reads the real time.</summary>
public sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public void Advance(TimeSpan by) => _now += by;

    public override DateTimeOffset GetUtcNow() => _now;
}
