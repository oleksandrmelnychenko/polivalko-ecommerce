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
        bool hasParentReceipt = false,
        string? parentDetailsJson = null) =>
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
            hasParentReceipt,
            parentDetailsJson);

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

    [Fact]
    public void Pos_cash_receipt_with_change_caps_cash_to_total_without_negative_other()
    {
        var parsed = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(
            entityType: "receipt",
            kind: "cash",
            total: 410m,
            detailsJson: """{"payment_type":"cash","cash":500,"cashless":0}"""));

        parsed.ShouldNotBeNull();
        parsed.IsPos.ShouldBeTrue();
        parsed.CashAmount.ShouldBe(500m);
        parsed.CardAmount.ShouldBe(0m);

        var methods = new Dictionary<string, GetSalesReport.PaymentAccumulator>(StringComparer.Ordinal);
        GetSalesReport.AllocateDocumentPayments(parsed, isReturn: false, [], methods);

        methods.ShouldContainKey("cash");
        methods["cash"].Amount.ShouldBe(410m);
        methods["cash"].Orders.ShouldBe(1);
        methods.ShouldNotContainKey("other");
    }

    [Fact]
    public void Pos_mixed_dntrade_receipt_with_cash_and_cashless_allocates_card_first_and_strips_cash_change()
    {
        var exactMixed = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(
            entityType: "receipt",
            kind: "cash",
            total: 750m,
            detailsJson: """{"payment_type":"mixed","cash":250,"cashless":500}"""));

        exactMixed.ShouldNotBeNull();
        exactMixed.CashAmount.ShouldBe(250m);
        exactMixed.CardAmount.ShouldBe(500m);

        var methods = new Dictionary<string, GetSalesReport.PaymentAccumulator>(StringComparer.Ordinal);
        GetSalesReport.AllocateDocumentPayments(exactMixed, isReturn: false, [], methods);

        methods["card_pos"].Amount.ShouldBe(500m);
        methods["card_pos"].Orders.ShouldBe(1);
        methods["cash"].Amount.ShouldBe(250m);
        methods["cash"].Orders.ShouldBe(1);
        methods.ShouldNotContainKey("other");

        // Mixed receipt where customer handed 300 UAH cash for the 250 UAH cash portion (50 UAH change)
        var mixedWithChange = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(
            entityType: "receipt",
            kind: "cash",
            total: 750m,
            detailsJson: """{"payment_type":"mixed","cash":300,"cashless":500}"""));

        mixedWithChange.ShouldNotBeNull();
        var changeMethods = new Dictionary<string, GetSalesReport.PaymentAccumulator>(StringComparer.Ordinal);
        GetSalesReport.AllocateDocumentPayments(mixedWithChange, isReturn: false, [], changeMethods);

        changeMethods["card_pos"].Amount.ShouldBe(500m);
        changeMethods["cash"].Amount.ShouldBe(250m);
        changeMethods.ShouldNotContainKey("other");
    }

    [Fact]
    public void Pos_return_without_payment_type_inherits_single_method_from_parent_receipt()
    {
        var parsed = GetSalesReport.ClassifyAndParseAccountingDoc(MakeRow(
            entityType: "customerReturn",
            kind: "back",
            total: -180m,
            hasParentReceipt: true,
            detailsJson: """{"payment_type":null}""",
            parentDetailsJson: """{"payment_type":"cashless","cash":0,"cashless":180}"""));

        parsed.ShouldNotBeNull();
        parsed.IsReturn.ShouldBeTrue();
        parsed.IsPos.ShouldBeTrue();
        parsed.ExplicitPaymentMethod.ShouldBe("card_pos");

        var methods = new Dictionary<string, GetSalesReport.PaymentAccumulator>(StringComparer.Ordinal);
        GetSalesReport.AllocateDocumentPayments(parsed, isReturn: true, [], methods);

        methods["card_pos"].Amount.ShouldBe(-180m);
        methods["card_pos"].Orders.ShouldBe(0);
        methods.ShouldNotContainKey("other");
    }

    [Fact]
    public void BuildByDay_leaves_compare_fields_null_past_clamped_previous_year_end()
    {
        var (query, errors) = ReportPeriod.Resolve(
            "custom",
            null,
            new DateOnly(2026, 1, 1),
            new DateOnly(2027, 1, 1),
            "previous_year",
            "all",
            new DateOnly(2027, 1, 1));

        errors.ShouldBeEmpty();
        query.ShouldNotBeNull();
        query.Days.ShouldBe(366);
        query.CompareFrom.ShouldBe(new DateOnly(2025, 1, 1));
        query.CompareTo.ShouldBe(new DateOnly(2025, 12, 31));

        var current = new GetSalesReport.WindowMetrics();
        current.Days[new DateOnly(2027, 1, 1)] = new GetSalesReport.DayAccumulator { GrossRevenue = 500m, Orders = 2 };
        var previous = new GetSalesReport.WindowMetrics();
        previous.Days[new DateOnly(2025, 12, 31)] = new GetSalesReport.DayAccumulator { GrossRevenue = 400m, Orders = 1 };

        var byDay = GetSalesReport.BuildByDay(query, current, previous);

        byDay.Count.ShouldBe(366);
        byDay[364].Date.ShouldBe(new DateOnly(2026, 12, 31));
        byDay[364].CompareDate.ShouldBe(new DateOnly(2025, 12, 31));
        byDay[364].CompareNetRevenue!.Value.ShouldBe("400.00");
        byDay[364].CompareOrders.ShouldBe(1);

        byDay[365].Date.ShouldBe(new DateOnly(2027, 1, 1));
        byDay[365].CompareDate.ShouldBeNull();
        byDay[365].CompareNetRevenue.ShouldBeNull();
        byDay[365].CompareOrders.ShouldBeNull();
        byDay[365].CompareAverageCheck.ShouldBeNull();
    }
}
