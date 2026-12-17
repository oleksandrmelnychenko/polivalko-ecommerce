using PoliValko.Console.Features.Reports;
using PoliValko.Ordering.Contracts;

namespace PoliValko.UnitTests.Console;

public sealed class SalesReportSupplierTests
{
    [Fact]
    public void Only_selected_items_count_towards_order_and_refund_totals()
    {
        var id = Guid.NewGuid();
        var first = Guid.NewGuid();
        var other = Guid.NewGuid();
        var date = DateTimeOffset.UtcNow;
        var data = new OrderReportData(
            [new(id, date, OrderStatus.Completed, default, "", 140m, 3, false)],
            [new(id, first, "A", "Один", 2, 100m), new(id, other, "B", "Два", 1, 40m)],
            [new(id, date, 90m, default, [new(first, "A", "Один", 1, 50m), new(other, "B", "Два", 1, 40m)])]);

        var result = GetSalesReport.FilterOrders(data, new HashSet<Guid> { first });

        result.Orders.Single().Total.ShouldBe(100m);
        result.Orders.Single().ItemQuantity.ShouldBe(2m);
        result.Items.Single().ProductId.ShouldBe(first);
        result.Refunds.Single().Amount.ShouldBe(50m);
        result.Refunds.Single().Lines.Single().ProductId.ShouldBe(first);
        data.Orders.Single().Total.ShouldBe(140m);
        var empty = GetSalesReport.FilterOrders(data, new HashSet<Guid>());
        empty.Items.ShouldBeEmpty();
        empty.Orders.ShouldBeEmpty();
        empty.Refunds.ShouldBeEmpty();
    }
}
