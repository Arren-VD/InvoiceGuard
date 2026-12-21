using InvoiceGuard.Infrastructure.Sqlite;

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

        var seed = await PoSeedData.LoadAsync(path);
        await database.SeedAsync(seed);
        logger.LogInformation("Seeded {Vendors} vendors and {Pos} POs from {Path}.",
            seed.Vendors.Count, seed.PurchaseOrders.Count, path);
    }
}
