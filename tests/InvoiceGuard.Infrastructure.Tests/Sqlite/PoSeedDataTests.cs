using InvoiceGuard.Infrastructure.Sqlite;

namespace InvoiceGuard.Infrastructure.Tests.Sqlite;

public class PoSeedDataTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ig-seed-{Guid.NewGuid():N}");

    public PoSeedDataTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string Write(string json)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static string DemoDataPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "samples", "demo-data.json")))
            dir = dir.Parent;
        return Path.Combine(dir!.FullName, "samples", "demo-data.json");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task LoadAsync_BlankPath_ThrowsArgumentException(string? path) =>
        await Assert.ThrowsAnyAsync<ArgumentException>(() => PoSeedData.LoadAsync(path!));

    [Fact]
    public async Task LoadAsync_MissingFile_ThrowsFileNotFound() =>
        await Assert.ThrowsAsync<FileNotFoundException>(() => PoSeedData.LoadAsync(Path.Combine(_dir, "nope.json")));

    [Fact]
    public async Task LoadAsync_JsonNull_ThrowsNamingPath()
    {
        var path = Write("null");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => PoSeedData.LoadAsync(path));
        Assert.Contains(path, ex.Message);
    }

    [Fact]
    public async Task LoadAsync_DemoData_ReadsVendorsPurchaseOrdersAndLimits()
    {
        var data = await PoSeedData.LoadAsync(DemoDataPath());
        Assert.Equal(2, data.Vendors.Count);
        Assert.Single(data.PurchaseOrders);
        Assert.Equal(2, data.AutoApproveLimits.Count);
    }

    [Fact]
    public async Task LoadAsync_DemoData_KeepsDecimalAmountsAndCurrency()
    {
        var data = await PoSeedData.LoadAsync(DemoDataPath());
        var po = data.PurchaseOrders[0];
        Assert.Equal("PO-55012", po.PoNumber);
        Assert.Equal(2420.00m, po.ApprovedTotal.Amount);
        Assert.Equal("EUR", po.ApprovedTotal.Currency);
        Assert.Equal(4, po.Lines.Count);
        Assert.Equal(349.50m, po.Lines[1].UnitPrice.Amount);
    }

    [Fact]
    public async Task LoadAsync_DemoData_ReadsVendorFlags()
    {
        var data = await PoSeedData.LoadAsync(DemoDataPath());
        Assert.True(data.Vendors[0].IsApproved);
        Assert.False(data.Vendors[1].IsApproved);
    }

    [Fact]
    public async Task LoadAsync_PascalCaseKeys_AreStillMatchedCaseInsensitively()
    {
        var path = Write("""{"Vendors":[],"PurchaseOrders":[],"AutoApproveLimits":[{"Amount":5,"Currency":"EUR"}]}""");
        var data = await PoSeedData.LoadAsync(path);
        Assert.Equal(5m, Assert.Single(data.AutoApproveLimits).Amount);
    }

    [Fact]
    public async Task LoadAsync_MalformedJson_Throws()
    {
        var path = Write("{ not json");
        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => PoSeedData.LoadAsync(path));
    }

    [Fact]
    public async Task LoadAsync_CancelledToken_Throws()
    {
        var path = Write("""{"vendors":[],"purchaseOrders":[],"autoApproveLimits":[]}""");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PoSeedData.LoadAsync(path, cts.Token));
    }
}
