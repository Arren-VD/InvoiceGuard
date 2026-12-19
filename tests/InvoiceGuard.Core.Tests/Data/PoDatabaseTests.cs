using InvoiceGuard.Core.Data;
using Microsoft.Data.Sqlite;

namespace InvoiceGuard.Core.Tests.Data;

public class PoDatabaseTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"ig-po-{Guid.NewGuid():N}.db");
    private string Cs => $"Data Source={_path};Pooling=False";

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch { }
    }

    private static readonly Vendor Acme = new("V1", "Acme BV", "BE 0123.456.789", "ap@acme.example", true);
    private static readonly Vendor Globex = new("V2", "Globex NV", null, null, false);

    private static PurchaseOrder Po(string number = "PO-1", decimal total = 1234.56m, params PurchaseOrderLine[] lines) =>
        new(number, "V1", "EUR", lines, new Money(total, "EUR"));

    private static PoSeedData Seed(PurchaseOrder[]? pos = null, Vendor[]? vendors = null, Money[]? limits = null) =>
        new(vendors ?? [Acme, Globex], pos ?? [Po()], limits ?? [new Money(500.25m, "EUR")]);

    private async Task<SqlitePoDatabase> SeededAsync(PoSeedData? data = null)
    {
        var db = new SqlitePoDatabase(Cs);
        await db.SeedAsync(data ?? Seed());
        return db;
    }

    private long Count(string table)
    {
        using var c = new SqliteConnection(Cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)cmd.ExecuteScalar()!;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Constructor_BlankConnectionString_Throws(string? cs) =>
        Assert.ThrowsAny<ArgumentException>(() => new SqlitePoDatabase(cs!));

    [Fact]
    public async Task Constructor_CalledTwiceOnSameDb_KeepsSeededRows()
    {
        await SeededAsync();
        _ = new SqlitePoDatabase(Cs);
        Assert.Equal(2L, Count("vendors"));
    }

    // VatKey

    [Theory]
    [InlineData("BE 0123.456.789", "BE0123456789")]
    [InlineData("be0123456789", "BE0123456789")]
    [InlineData("  nl-123 b01 ", "NL123B01")]
    public void VatKey_FormattedId_KeepsUpperCaseLettersAndDigits(string input, string expected) =>
        Assert.Equal(expected, SqlitePoDatabase.VatKey(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-.- ")]
    public void VatKey_BlankOrNoAlphanumerics_ReturnsNull(string? input) =>
        Assert.Null(SqlitePoDatabase.VatKey(input));

    // Purchase orders

    [Fact]
    public async Task FindPurchaseOrderAsync_UnknownNumber_ReturnsNull()
    {
        var db = await SeededAsync();
        Assert.Null(await db.FindPurchaseOrderAsync("PO-NOPE"));
    }

    [Fact]
    public async Task FindPurchaseOrderAsync_NullNumber_Throws()
    {
        var db = await SeededAsync();
        await Assert.ThrowsAsync<ArgumentNullException>(() => db.FindPurchaseOrderAsync(null!));
    }

    [Fact]
    public async Task FindPurchaseOrderAsync_PaddedNumber_IsTrimmed()
    {
        var db = await SeededAsync();
        var po = await db.FindPurchaseOrderAsync("  PO-1 ");
        Assert.Equal("PO-1", po?.PoNumber);
    }

    [Fact]
    public async Task FindPurchaseOrderAsync_DifferentCase_ReturnsNull()
    {
        var db = await SeededAsync();
        Assert.Null(await db.FindPurchaseOrderAsync("po-1"));
    }

    [Fact]
    public async Task FindPurchaseOrderAsync_KnownPo_ReturnsExactDecimalTotalInPoCurrency()
    {
        var db = await SeededAsync();
        var po = await db.FindPurchaseOrderAsync("PO-1");
        Assert.NotNull(po);
        Assert.Equal(1234.56m, po.ApprovedTotal.Amount);
        Assert.Equal("EUR", po.ApprovedTotal.Currency);
        Assert.Equal("V1", po.VendorId);
        Assert.Equal("EUR", po.Currency);
    }

    [Fact]
    public async Task FindPurchaseOrderAsync_PoWithLines_ReturnsLinesInOrderWithExactAmounts()
    {
        var lines = new[]
        {
            new PurchaseOrderLine("Widget", 2.5m, new Money(0.1m, "EUR")),
            new PurchaseOrderLine("Gadget", 10m, new Money(19.99m, "EUR")),
            new PurchaseOrderLine("Aardvark", 1m, new Money(3m, "EUR")),
        };
        var db = await SeededAsync(Seed([Po(lines: lines)]));

        var po = await db.FindPurchaseOrderAsync("PO-1");

        Assert.Equal(["Widget", "Gadget", "Aardvark"], po!.Lines.Select(l => l.Description));
        Assert.Equal(2.5m, po.Lines[0].Quantity);
        Assert.Equal(new Money(0.1m, "EUR"), po.Lines[0].UnitPrice);
        Assert.Equal(new Money(19.99m, "EUR"), po.Lines[1].UnitPrice);
    }

    [Fact]
    public async Task FindPurchaseOrderAsync_PoWithoutLines_ReturnsEmptyLines()
    {
        var db = await SeededAsync();
        Assert.Empty((await db.FindPurchaseOrderAsync("PO-1"))!.Lines);
    }

    // Vendors

    [Fact]
    public async Task FindVendorAsync_KnownVatId_ReturnsVendor()
    {
        var db = await SeededAsync();
        var v = await db.FindVendorAsync("BE 0123.456.789", null);
        Assert.Equal(Acme, v);
    }

    [Fact]
    public async Task FindVendorAsync_VatIdInDifferentFormat_StillMatches()
    {
        var db = await SeededAsync();
        Assert.Equal("V1", (await db.FindVendorAsync("be-0123456789", "Someone Else"))?.VendorId);
    }

    [Fact]
    public async Task FindVendorAsync_VatIdWinsOverName()
    {
        var db = await SeededAsync();
        Assert.Equal("V1", (await db.FindVendorAsync("BE0123456789", "Globex NV"))?.VendorId);
    }

    [Fact]
    public async Task FindVendorAsync_UnknownVatIdButKnownName_FallsBackToName()
    {
        var db = await SeededAsync();
        Assert.Equal("V2", (await db.FindVendorAsync("XX999", "Globex NV"))?.VendorId);
    }

    [Fact]
    public async Task FindVendorAsync_NameDifferentCaseAndPadded_Matches()
    {
        var db = await SeededAsync();
        Assert.Equal("V1", (await db.FindVendorAsync(null, "  acme bv "))?.VendorId);
    }

    [Fact]
    public async Task FindVendorAsync_PartialName_ReturnsNull()
    {
        var db = await SeededAsync();
        Assert.Null(await db.FindVendorAsync(null, "Acme"));
    }

    [Fact]
    public async Task FindVendorAsync_NameWithSqlWildcards_DoesNotMatchEverything()
    {
        var db = await SeededAsync();
        Assert.Null(await db.FindVendorAsync(null, "%"));
        Assert.Null(await db.FindVendorAsync(null, "' OR 1=1 --"));
    }

    [Fact]
    public async Task FindVendorAsync_NeitherGiven_ReturnsNull()
    {
        var db = await SeededAsync();
        Assert.Null(await db.FindVendorAsync(null, null));
        Assert.Null(await db.FindVendorAsync("  ", " "));
    }

    [Fact]
    public async Task FindVendorAsync_UnapprovedVendorWithNullFields_RoundTrips()
    {
        var db = await SeededAsync();
        var v = await db.FindVendorAsync(null, "Globex NV");
        Assert.Equal(Globex, v);
        Assert.False(v!.IsApproved);
    }

    // Limits

    [Fact]
    public async Task GetAutoApproveLimitAsync_KnownCurrency_ReturnsExactMoney()
    {
        var db = await SeededAsync();
        Assert.Equal(new Money(500.25m, "EUR"), await db.GetAutoApproveLimitAsync("EUR"));
    }

    [Fact]
    public async Task GetAutoApproveLimitAsync_UnknownCurrency_ReturnsNull()
    {
        var db = await SeededAsync();
        Assert.Null(await db.GetAutoApproveLimitAsync("USD"));
    }

    // Seeding

    [Fact]
    public async Task SeedAsync_Twice_ReplacesInsteadOfDuplicating()
    {
        var db = await SeededAsync();
        await db.SeedAsync(Seed());
        Assert.Equal(2L, Count("vendors"));
        Assert.Equal(1L, Count("purchase_orders"));
        Assert.Equal(1L, Count("approval_limits"));
    }

    [Fact]
    public async Task SeedAsync_ReseedPoWithFewerLines_ReplacesLines()
    {
        var two = new[]
        {
            new PurchaseOrderLine("A", 1m, new Money(1m, "EUR")),
            new PurchaseOrderLine("B", 1m, new Money(2m, "EUR")),
        };
        var db = await SeededAsync(Seed([Po(lines: two)]));

        await db.SeedAsync(Seed([Po(lines: two[1])]));

        var po = await db.FindPurchaseOrderAsync("PO-1");
        Assert.Equal("B", Assert.Single(po!.Lines).Description);
    }

    [Fact]
    public async Task SeedAsync_ReseedChangesLimitAndVendor_UsesNewValues()
    {
        var db = await SeededAsync();
        await db.SeedAsync(Seed(vendors: [Acme with { IsApproved = false }], limits: [new Money(9m, "EUR")]));
        Assert.Equal(new Money(9m, "EUR"), await db.GetAutoApproveLimitAsync("EUR"));
        Assert.False((await db.FindVendorAsync("BE0123456789", null))!.IsApproved);
    }

    [Fact]
    public async Task SeedAsync_FailureHalfway_RollsBackEverything()
    {
        var db = new SqlitePoDatabase(Cs);
        // The second PO has a null description, which violates NOT NULL after the first vendor/PO were written.
        var bad = new PurchaseOrder("PO-2", "V1", "EUR",
            [new PurchaseOrderLine(null!, 1m, new Money(1m, "EUR"))], new Money(1m, "EUR"));

        await Assert.ThrowsAnyAsync<Exception>(() => db.SeedAsync(Seed([Po(), bad])));

        Assert.Equal(0L, Count("vendors"));
        Assert.Equal(0L, Count("purchase_orders"));
    }

    [Fact]
    public async Task SeedAsync_NullData_Throws()
    {
        var db = new SqlitePoDatabase(Cs);
        await Assert.ThrowsAsync<ArgumentNullException>(() => db.SeedAsync(null!));
    }
}
