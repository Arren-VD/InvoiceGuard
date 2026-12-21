using System.Text.Json;
using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Infrastructure.Sqlite;

/// <summary>Demo or test data for <see cref="SqlitePoDatabase.SeedAsync"/>. Synthetic only (SEC-7).</summary>
public sealed record PoSeedData(
    IReadOnlyList<Vendor> Vendors,
    IReadOnlyList<PurchaseOrder> PurchaseOrders,
    IReadOnlyList<Money> AutoApproveLimits)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Reads seed data from a JSON file such as <c>samples/demo-data.json</c>.</summary>
    public static async Task<PoSeedData> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<PoSeedData>(stream, JsonOptions, cancellationToken)
               ?? throw new InvalidOperationException($"'{path}' holds no seed data.");
    }
}
