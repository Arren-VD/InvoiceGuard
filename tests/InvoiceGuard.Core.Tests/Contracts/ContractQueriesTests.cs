using InvoiceGuard.Core.Contracts;
using InvoiceGuard.Core.Domain;

namespace InvoiceGuard.Core.Tests.Contracts;

public class ContractQueriesTests
{
    private static Invoice Inv(params string?[] descriptions) => new("INV-1", null, null, "Acme", null, null, "EUR",
        [.. descriptions.Select(d => new LineItem(d, 1m, null, null, null))], null, null, null);

    [Fact]
    public void Build_NoLines_HasPaymentAndSurchargeQueries() =>
        Assert.Equal([ContractQueries.PaymentTerms, ContractQueries.Surcharges], ContractQueries.Build(Inv()));

    [Fact]
    public void Build_Lines_AddOnePriceQueryEach()
    {
        var queries = ContractQueries.Build(Inv("Widget", "Gadget"));

        Assert.Equal(["agreed unit price for Widget", "agreed unit price for Gadget"], queries.Skip(2));
    }

    [Fact]
    public void Build_DuplicateDescriptionsDifferingInCase_AreDeduplicated()
    {
        var queries = ContractQueries.Build(Inv("Widget", "WIDGET", "widget"));

        Assert.Equal(3, queries.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Build_EmptyDescription_IsSkipped(string? description) =>
        Assert.Equal(2, ContractQueries.Build(Inv(description)).Count);

    [Fact]
    public void Build_MoreThanTenLines_AtMostTenPriceQueries()
    {
        var queries = ContractQueries.Build(Inv([.. Enumerable.Range(0, 15).Select(i => $"item {i}")]));

        Assert.Equal(2 + ContractQueries.MaxLineQueries, queries.Count);
        Assert.Equal("agreed unit price for item 0", queries[2]);
    }

    [Fact]
    public void Build_ControlCharacters_AreRemoved()
    {
        var queries = ContractQueries.Build(Inv("Wid\r\nget\t\u0007x"));

        Assert.Equal("agreed unit price for Wid get x", queries[2]);
    }

    [Fact]
    public void Build_LongDescription_IsCappedAt120Chars()
    {
        var queries = ContractQueries.Build(Inv(new string('a', 500)));

        Assert.Equal("agreed unit price for ".Length + 120, queries[2].Length);
    }

    [Fact]
    public void Build_NullInvoice_Throws() =>
        Assert.Throws<ArgumentNullException>(() => ContractQueries.Build(null!));

    [Fact]
    public void Describe_Queries_ListsEachOne()
    {
        var text = ContractQueries.Describe(["a", "b"]);

        Assert.Contains("- a", text);
        Assert.Contains("- b", text);
    }
}
