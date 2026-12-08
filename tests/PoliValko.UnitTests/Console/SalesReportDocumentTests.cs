using PoliValko.Console.Features.Reports;

namespace PoliValko.UnitTests.Console;

public sealed class SalesReportDocumentTests
{
    private static readonly DateOnly SampleDay = new(2026, 12, 5);

    private static GetSalesReport.AccountingDocRow MakeRow(
        string sourceAccount = "valko-dntrade",
        string sourceId = "doc-1",
        string entityType = "invoice",
        string kind = "out",
        string status = "active",
        string currency = "UAH",
        string parentRef = "",
        string parentKind = "",
        DateOnly? day = null,
        decimal? total = 500m,
        Guid? partnerId = null,
        string partnerRef = "",
        string partnerTitle = "",
        string origin = "",
        string detailsJson = "{}",
        bool hasParentInvoice = false,
        bool hasParentReceipt = false) =>
        new(
            Guid.NewGuid(),
            sourceAccount,
            sourceId,
            entityType,
            kind,
            status,
            currency,
            parentRef,
            parentKind,
            day ?? SampleDay,
            total,
            partnerId,
            partnerRef,
            partnerTitle,
            origin,
            detailsJson,
            hasParentInvoice,
            hasParentReceipt);

    [Theory]
    [InlineData("active")]
    [InlineData("posted")]
    [InlineData("активний")]
    [InlineData("активна")]
    [InlineData("Активна")]
    public void Pulled_invoice_accepts_active_and_posted_statuses(string status)
    {
        var parsed = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(status: status));

        parsed.ShouldNotBeNull();
        parsed.Category.ShouldBe(GetSalesReport.AccountingDocCategory.Sale);
        parsed.IsPos.ShouldBeFalse();
        parsed.IsReturn.ShouldBeFalse();
    }

    [Fact]
    public void Pulled_invoice_accepts_blank_header_status_when_body_status_is_active()
    {
        var parsed = GetSalesReport.ClassifyAndParseAccountingDoc(
            MakeRow(status: "", detailsJson: """{"status":"active","currency_iso":"980"}"""));

        parsed.ShouldNotBeNull();
        parsed.Category.ShouldBe(GetSalesReport.AccountingDocCategory.Sale);
    }

    [Theory]
    [InlineData("draft", "")]
    [InlineData("cancelled", "")]
    [InlineData("deleted", "")]
    [InlineData("inactive", "")]
    [InlineData("deactivated", "")]
    [InlineData("видалена", "")]
    [InlineData("чернетка", "")]
    [InlineData("active", "deleted")]
    [InlineData("active", "cancelled")]
    [InlineData("active", "чернетка")]
    [InlineData("", "")]
    public void Pulled_document_rejects_inactive_or_missing_statuses(string headerStatus, string bodyStatus)
    {
        var details = string.IsNullOrEmpty(bodyStatus) ? "{}" : $$"""{"status":"{{bodyStatus}}"}""";
        var parsed = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(status: headerStatus, detailsJson: details));

        parsed.ShouldBeNull();
    }

    [Fact]
    public void Native_document_requires_posted_status()
    {
        var posted = GetSalesReport.ClassifyAndParseAccountingDoc(
            MakeRow(sourceAccount: "polivalko-native", status: "posted", origin: "pos"));
        var activeNotPosted = GetSalesReport.ClassifyAndParseAccountingDoc(
            MakeRow(sourceAccount: "polivalko-native", status: "active", origin: "pos"));
        var draft = GetSalesReport.ClassifyAndParseAccountingDoc(
            MakeRow(sourceAccount: "polivalko-native", status: "draft"));

        posted.ShouldNotBeNull();
        posted.IsPos.ShouldBeTrue();
        activeNotPosted.ShouldBeNull();
        draft.ShouldBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("out")]
    [InlineData("sale")]
    [InlineData("cash")]
    [InlineData("receipt")]
    public void Native_receipt_accepts_blank_out_sale_and_receipt_kinds(string kind)
    {
        var parsed = GetSalesReport.ClassifyAndParseAccountingDoc(
            MakeRow(sourceAccount: "polivalko-native", entityType: "receipt", kind: kind, status: "posted"));

        parsed.ShouldNotBeNull();
        parsed.Category.ShouldBe(GetSalesReport.AccountingDocCategory.Receipt);
        parsed.IsPos.ShouldBeTrue();
        parsed.IsReturn.ShouldBeFalse();
    }

    [Fact]
    public void Native_receipt_excludes_non_sale_kind_and_invoice_linked_receipts()
    {
        GetSalesReport.ClassifyAndParseAccountingDoc(
            MakeRow(sourceAccount: "polivalko-native", entityType: "receipt", kind: "in", status: "posted")).ShouldBeNull();
        GetSalesReport.ClassifyAndParseAccountingDoc(
            MakeRow(sourceAccount: "polivalko-native", entityType: "receipt", kind: "", status: "posted", hasParentInvoice: true)).ShouldBeNull();
    }

    [Theory]
    [InlineData("invoice", "out", "Sale", false)]
    [InlineData("invoice", "3", "Sale", false)]
    [InlineData("invoice", "sale", "Sale", false)]
    [InlineData("invoice", "salesInvoice", "Sale", false)]
    [InlineData("invoice", "Видаткова накладна", "Sale", false)]
    [InlineData("receipt", "cash", "Receipt", true)]
    [InlineData("receipt", "6", "Receipt", true)]
    [InlineData("receipt", "saleByReceipt", "Receipt", true)]
    [InlineData("customerReturn", "7", "Return", false)]
    [InlineData("customerReturn", "back", "Return", false)]
    [InlineData("customerReturn", "customerReturn", "Return", false)]
    [InlineData("customerReturn", "Повернення товару", "Return", false)]
    public void Classifies_pulled_document_kinds_and_channels(
        string entityType,
        string kind,
        string expectedCategoryName,
        bool expectedIsPos)
    {
        var expectedCategory = Enum.Parse<GetSalesReport.AccountingDocCategory>(expectedCategoryName);
        var parsed = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(entityType: entityType, kind: kind));

        parsed.ShouldNotBeNull();
        parsed.Category.ShouldBe(expectedCategory);
        parsed.IsPos.ShouldBe(expectedIsPos);
        parsed.IsReturn.ShouldBe(expectedCategory == GetSalesReport.AccountingDocCategory.Return);
    }

    [Fact]
    public void Excludes_non_sale_kinds_and_invoice_linked_receipts()
    {
        GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(entityType: "invoice", kind: "in")).ShouldBeNull();
        GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(entityType: "invoice", kind: "2")).ShouldBeNull();
        GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(entityType: "invoice", kind: "cash")).ShouldBeNull();
        GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(entityType: "receipt", kind: "cash", hasParentInvoice: true)).ShouldBeNull();
    }

    [Fact]
    public void Return_linked_to_receipt_maps_to_pos_and_normalizes_negative_amounts()
    {
        var parsed = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(
            entityType: "customerReturn",
            kind: "7",
            total: -320.50m,
            hasParentReceipt: true,
            detailsJson: """{"products":[{"product":{"code":"C1","title":"Шланг"},"quantity":-2,"total":-320.50}]}"""));

        parsed.ShouldNotBeNull();
        parsed.IsReturn.ShouldBeTrue();
        parsed.IsPos.ShouldBeTrue();
        parsed.Total.ShouldBe(320.50m);
        parsed.Lines.Count.ShouldBe(1);
        parsed.Lines[0].Quantity.ShouldBe(2m);
        parsed.Lines[0].Total.ShouldBe(320.50m);
    }

    [Theory]
    [InlineData("UAH", "", true)]
    [InlineData("980", "", true)]
    [InlineData("", "980", true)]
    [InlineData("", "UAH", true)]
    [InlineData("", "", true)]
    [InlineData("USD", "", false)]
    [InlineData("UAH", "EUR", false)]
    [InlineData("", "USD", false)]
    public void Filters_currency_to_hryvnia(string headerCurrency, string bodyCurrency, bool expectedIncluded)
    {
        var details = string.IsNullOrEmpty(bodyCurrency) ? "{}" : $$"""{"currency_iso":"{{bodyCurrency}}"}""";
        var parsed = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(currency: headerCurrency, detailsJson: details));

        (parsed is not null).ShouldBe(expectedIncluded);
    }

    [Theory]
    [InlineData("valko-dntrade", """{"date":"2026-12-05 14:23:00"}""", 14)]
    [InlineData("valko-dntrade", """{"date":"2026-12-05T23:15:00Z"}""", 23)]
    [InlineData("valko-dntrade", """{"date":"05.12.2026 09:40:00"}""", 9)]
    [InlineData("valko-dntrade", """{"date":"2026-12-05T16:10:00+02:00"}""", 16)]
    [InlineData("valko-dntrade", """{"created_at":"2026-12-05T23:15:00Z"}""", 23)]
    [InlineData("polivalko-native", """{"pos":{"createdAt":"2026-12-05T12:00:00Z"}}""", 14)]
    public void Resolves_kyiv_document_hour_for_naive_and_utc_timestamps(string sourceAccount, string detailsJson, int expectedHour)
    {
        var status = sourceAccount == "polivalko-native" ? "posted" : "active";
        var parsed = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(
            sourceAccount: sourceAccount,
            status: status,
            detailsJson: detailsJson));

        parsed.ShouldNotBeNull();
        GetSalesReport.ResolveDocumentHour(parsed).ShouldBe(expectedHour);
    }

    [Fact]
    public void Extracts_payment_methods_from_pulled_details_shapes()
    {
        var splitReceipt = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(
            entityType: "receipt",
            kind: "cash",
            total: 900m,
            detailsJson: """{"cash_sum":400,"card_sum":500}"""));
        splitReceipt.ShouldNotBeNull();
        splitReceipt.CashAmount.ShouldBe(400m);
        splitReceipt.CardAmount.ShouldBe(500m);

        var arrayReceipt = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(
            entityType: "receipt",
            kind: "cash",
            total: 700m,
            detailsJson: """{"payments":[{"type":"готівка","amount":200},{"type":"Термінал","sum":500}]}"""));
        arrayReceipt.ShouldNotBeNull();
        arrayReceipt.CashAmount.ShouldBe(200m);
        arrayReceipt.CardAmount.ShouldBe(500m);

        var bankInvoice = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(
            entityType: "invoice",
            kind: "out",
            total: 1500m,
            detailsJson: """{"payment_type":"безготівковий"}"""));
        bankInvoice.ShouldNotBeNull();
        bankInvoice.ExplicitPaymentMethod.ShouldBe("bank_transfer");

        var cardReceipt = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(
            entityType: "receipt",
            kind: "cash",
            total: 350m,
            detailsJson: """{"payment_type":"безготівковий"}"""));
        cardReceipt.ShouldNotBeNull();
        cardReceipt.ExplicitPaymentMethod.ShouldBe("card_pos");
    }
}
