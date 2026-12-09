using System.Globalization;
using PoliValko.Console.Features.Accounting;

namespace PoliValko.UnitTests.Console;

public sealed class AccountingFixesUnitTests
{
    [Theory]
    [InlineData("1.234,56", "1234.56")]
    [InlineData("1.234.567,89", "1234567.89")]
    [InlineData("1,234.56", "1234.56")]
    [InlineData("1,234,567.89", "1234567.89")]
    [InlineData("1 234,50 грн", "1234.50")]
    [InlineData("1\u00A0234,50 ₴", "1234.50")]
    [InlineData("1,234,567", "1234567")]
    [InlineData("1.234.567", "1234567")]
    [InlineData("19,20", "19.20")]
    [InlineData("29.50", "29.50")]
    [InlineData("-10", "-10")]
    [InlineData("-1.234,56", "-1234.56")]
    public void SupplierOffers_ParseDecimal_handles_european_and_us_number_formats(string raw, string expected)
    {
        SupplierOffers.ParseDecimal(raw).ShouldBe(decimal.Parse(expected, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    public void SupplierOffers_ParseDecimal_returns_null_for_empty_or_invalid_inputs(string? raw)
    {
        SupplierOffers.ParseDecimal(raw).ShouldBeNull();
    }

    [Fact]
    public void InvoiceWorkflow_TryParseDropshipSupplierDecrements_reads_recorded_map_and_handles_empty_or_legacy()
    {
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var json = $$$"""{"role":"incoming","supplierStockDecrements":{"{{{p1:D}}}":3.5,"{{{p2:D}}}":0}}""";

        InvoiceWorkflow.TryParseDropshipSupplierDecrements(json, out var decrements).ShouldBeTrue();
        decrements.Count.ShouldBe(1);
        decrements[p1].ShouldBe(3.5m);

        // Empty recorded object means 0 stock was actually decremented (clamped at 0), NOT legacy fallback.
        InvoiceWorkflow.TryParseDropshipSupplierDecrements("""{"role":"incoming","supplierStockDecrements":{}}""", out var empty).ShouldBeTrue();
        empty.ShouldBeEmpty();

        // Legacy receipt without supplierStockDecrements key returns false to allow backward-compatible fallback.
        InvoiceWorkflow.TryParseDropshipSupplierDecrements("""{"role":"incoming"}""", out var legacy).ShouldBeFalse();
        legacy.ShouldBeEmpty();

        InvoiceWorkflow.TryParseDropshipSupplierDecrements(null, out _).ShouldBeFalse();
    }
}
