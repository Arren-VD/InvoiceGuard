using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;
using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Infrastructure;
using InvoiceGuard.Infrastructure.Sqlite;

namespace InvoiceGuard.Web;

/// <summary>Loads the synthetic demo vendors, POs, limits and contracts at startup, so the UI works on a fresh database.</summary>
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

    /// <summary>
    /// Indexes the demo contracts and policies. A failure is logged, not fatal: the app still starts, and every invoice
    /// whose contract check can't run is escalated (fail closed).
    /// </summary>
    public static async Task IngestAsync(KnowledgeIngester ingester, InvoiceGuardOptions options, string path,
        ILogger logger)
    {
        if (!Directory.Exists(path))
        {
            logger.LogWarning("Knowledge folder {Path} not found; no contracts are indexed.", path);
            return;
        }

        try
        {
            var documents = await KnowledgeFolder.LoadAsync(path);
            var report = await ingester.IngestAsync(InvoiceRun.Start(options), documents);
            logger.LogInformation("Knowledge index: {Added} added, {Updated} updated, {Unchanged} unchanged, " +
                "{Removed} removed from {Path}.", report.Added, report.Updated, report.Unchanged, report.Removed, path);
            foreach (var error in report.Errors)
                logger.LogWarning("Not indexed: {Error}", error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            logger.LogWarning("The knowledge folder {Path} could not be read: {Message}", path, ex.Message);
        }
    }
}
