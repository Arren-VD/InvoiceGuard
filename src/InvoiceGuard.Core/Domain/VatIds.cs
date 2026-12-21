namespace InvoiceGuard.Core.Domain;

/// <summary>Pure helpers for VAT ids, shared by the policy engine and the data layer.</summary>
public static class VatIds
{
    /// <summary>Normalises a VAT id for comparison: letters and digits only, upper case.</summary>
    public static string? Key(string? vatId)
    {
        if (string.IsNullOrWhiteSpace(vatId)) return null;
        var key = new string([.. vatId.Where(char.IsAsciiLetterOrDigit)]).ToUpperInvariant();
        return key.Length == 0 ? null : key;
    }
}
