using System.Text.Json;
using InvoiceGuard.Core.Data;

namespace InvoiceGuard.Web;

/// <summary>Loads the synthetic demo vendors, POs and limits at startup, so the UI works on a fresh database.</summary>
internal static class DemoData
{
    public static async Task SeedAsync(SqlitePoDatabase database, string path, ILogger logger)
    {
        if (!File.Exists(path))
        {
            logger.LogWarning("Demo data file {Path} not found; the PO database is not seeded.", path);
            return;
        }

        var seed = JsonSerializer.Deserialize<PoSeedData>(await File.ReadAllTextAsync(path),
                       new JsonSerializerOptions(JsonSerializerDefaults.Web))
                   ?? throw new InvalidOperationException($"'{path}' holds no seed data.");
        await database.SeedAsync(seed);
        logger.LogInformation("Seeded {Vendors} vendors and {Pos} POs from {Path}.",
            seed.Vendors.Count, seed.PurchaseOrders.Count, path);
    }
}
