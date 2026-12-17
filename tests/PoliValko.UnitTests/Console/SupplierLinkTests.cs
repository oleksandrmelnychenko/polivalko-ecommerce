using PoliValko.Console.Features.Accounting;
using PoliValko.Console.Features.Analytics;

namespace PoliValko.UnitTests.Console;

public sealed class SupplierLinkTests
{
    [Fact]
    public void Requires_real_partner_nonempty_proof_and_unique_items_but_allows_earlier_documents()
    {
        var today = new DateOnly(2026, 12, 17);
        var request = new SupplierLinkInput(today.AddDays(-30), today.AddDays(-1), today.AddYears(-2),
            Guid.NewGuid(), "Прибуткова №1593", ["8751"]);
        SupplierLinks.Valid(request, today).ShouldBeTrue();
        SupplierLinks.Valid(request with { Document = "   " }, today).ShouldBeFalse();
        SupplierLinks.Valid(request with { Document = new string('a', 201) }, today).ShouldBeFalse();
        SupplierLinks.Valid(request with { Keys = [] }, today).ShouldBeFalse();
        SupplierLinks.Valid(request with { Keys = ["8751", "8751"] }, today).ShouldBeFalse();
        SupplierLinks.Valid(request with { PartnerId = Guid.Empty }, today).ShouldBeFalse();
        SupplierLinks.Valid(request with { Day = today }, today).ShouldBeFalse();
        SupplierLinks.Valid(request with { Day = today.AddDays(1), To = today.AddDays(2) }, today).ShouldBeFalse();
    }

    [Fact]
    public void Unmatched_document_rows_go_to_exactly_one_group()
    {
        var selected = new BusinessAnalyticsClient.SupplierScope([], ["abc"], false);
        var missing = new BusinessAnalyticsClient.SupplierScope([], ["abc"], true);
        selected.IncludesSalesRow(null, "dntrade:ABC").ShouldBeTrue();
        selected.IncludesSalesRow(null, "native:abc").ShouldBeFalse();
        selected.IncludesSalesRow(Guid.NewGuid(), "dntrade:abc").ShouldBeFalse();
        missing.IncludesSalesRow(null, "dntrade:abc").ShouldBeFalse();
        missing.IncludesSalesRow(null, "dntrade:xyz").ShouldBeTrue();
        missing.IncludesArchive(null).ShouldBeTrue();
    }
}
