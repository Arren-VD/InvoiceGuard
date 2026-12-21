namespace InvoiceGuard.Core.Domain;

/// <summary>An amount of money. The currency code (ISO 4217, e.g. "EUR") always travels with the amount.</summary>
public sealed record Money(decimal Amount, string Currency)
{
    public override string ToString() => $"{Amount} {Currency}";
}
