using InvoiceGuard.Core.Retrieval;

namespace InvoiceGuard.Core.Tests.Retrieval;

public class ClauseFilterTests
{
    private static Clause Make(string? vendor = "V1", DateOnly? from = null, DateOnly? to = null) => new("d#a", "d", "T",
        vendor is null ? KnowledgeKind.Policy : KnowledgeKind.Contract, vendor, from, to, "A", "text");

    private static readonly DateOnly Day = new(2026, 6, 15);

    [Fact]
    public void Matches_OwnVendorContract_IsIncluded() =>
        Assert.True(new ClauseFilter("V1", null).Matches(Make("V1")));

    [Fact]
    public void Matches_OtherVendorContract_IsExcluded() =>
        Assert.False(new ClauseFilter("V2", null).Matches(Make("V1")));

    [Fact]
    public void Matches_VendorIdDiffersInCase_IsExcluded() =>
        Assert.False(new ClauseFilter("v1", null).Matches(Make("V1")));

    [Fact]
    public void Matches_Policy_IsAlwaysIncluded()
    {
        Assert.True(new ClauseFilter("V2", null).Matches(Make(null)));
        Assert.True(new ClauseFilter(null, null).Matches(Make(null)));
    }

    [Fact]
    public void Matches_NullFilterVendor_ExcludesContracts() =>
        Assert.False(new ClauseFilter(null, null).Matches(Make("V1")));

    [Fact]
    public void Matches_AsOfBeforeEffectiveFrom_IsExcluded() =>
        Assert.False(new ClauseFilter("V1", Day).Matches(Make(from: Day.AddDays(1))));

    [Fact]
    public void Matches_AsOfAfterEffectiveTo_IsExcluded() =>
        Assert.False(new ClauseFilter("V1", Day).Matches(Make(to: Day.AddDays(-1))));

    [Fact]
    public void Matches_AsOfOnBoundaries_IsIncluded()
    {
        Assert.True(new ClauseFilter("V1", Day).Matches(Make(from: Day)));
        Assert.True(new ClauseFilter("V1", Day).Matches(Make(to: Day)));
    }

    [Fact]
    public void Matches_OpenEndedDates_IsIncluded() =>
        Assert.True(new ClauseFilter("V1", Day).Matches(Make()));

    [Fact]
    public void Matches_NullAsOf_IgnoresDates() =>
        Assert.True(new ClauseFilter("V1", null).Matches(Make(from: new DateOnly(2030, 1, 1), to: new DateOnly(2030, 2, 1))));

    [Fact]
    public void Matches_ExpiredPolicy_IsExcluded() =>
        Assert.False(new ClauseFilter("V1", Day).Matches(Make(null, to: Day.AddDays(-1))));

    [Fact]
    public void Matches_NullClause_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new ClauseFilter("V1", null).Matches(null!));
}
