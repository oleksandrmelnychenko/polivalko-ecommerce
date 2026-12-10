using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Ordering.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Reports;

internal static partial class GetSalesReport
{
    private const string WalkInPartnerName = "Кінцевий споживач";
    private const string RetailWalkInPartnerName = "Роздрібний покупець";
    private const string NativeAccount = "polivalko-native";
    private const decimal MaxReasonableAmount = 1_000_000_000_000_000m;

    private static readonly string[] PaymentMethodOrder =
    [
        "cash",
        "card_pos",
        "online_card",
        "bank_transfer",
        "cod",
        "pay_on_pickup",
        "other",
    ];

    private static readonly HashSet<string> ActiveStatuses = new(StringComparer.Ordinal)
    {
        "active",
        "posted",
        "активний",
        "активна",
    };

    private static readonly HashSet<string> InactiveStatuses = new(StringComparer.Ordinal)
    {
        "inactive",
        "deactivated",
        "deleted",
        "draft",
        "cancelled",
        "canceled",
        "видалений",
        "видалена",
        "деактивований",
        "деактивована",
        "чернетка",
    };

    private static readonly HashSet<string> SaleKinds = new(StringComparer.Ordinal)
    {
        "3",
        "out",
        "sale",
        "salesinvoice",
        "outgoinginvoice",
        "видаткованакладна",
    };

    private static readonly HashSet<string> ReceiptKinds = new(StringComparer.Ordinal)
    {
        "6",
        "cash",
        "receipt",
        "salereceipt",
        "salebyreceipt",
        "продажпочеку",
        "продажапочеку",
    };

    private static readonly HashSet<string> ReturnKinds = new(StringComparer.Ordinal)
    {
        "7",
        "back",
        "return",
        "customerreturn",
        "поверненнятовару",
    };

    private static readonly HashSet<string> OtherDocumentKinds = new(StringComparer.Ordinal)
    {
        "1", "2", "4", "5", "8", "9", "10", "11", "12", "13", "14", "15", "16", "17", "18",
        "start", "in", "comming", "move", "inventarization", "backfromprovider", "correct", "order",
        "paymentinvoice", "purchaseinvoice", "incominginvoice", "stockreceipt", "stocktransfer", "writeoff",
        "employeesale", "inventory", "employeereturn", "supplierreturn", "purchaseorder", "onlineorder",
        "рахунокнаоплату", "прихіднанакладна", "прибуткованакладна", "оприбуткуваннятоварів",
        "переміщеннятоварів", "списаннятовару", "продажтоваруврахунокзарплати", "продажатоваруврахунокзарплати",
        "інвентаризаціятоварів", "поверненнявідспівробітника", "поверненнятоварівпостачальнику",
        "оприбуткуваннятоварівзвиробництва", "коригуваннязалишківнаскладах", "розфасовкатоварівзвиробництва",
        "звітвиробничоїзміни", "замовленнятовару", "онлайнзамовлення",
    };

    internal enum AccountingDocCategory
    {
        None,
        Sale,
        Receipt,
        Return,
    }

    internal sealed record AccountingDocRow(
        Guid Id,
        string SourceAccount,
        string SourceId,
        string EntityType,
        string Kind,
        string Status,
        string Currency,
        string ParentRef,
        string ParentKind,
        DateOnly Day,
        decimal? Total,
        Guid? PartnerId,
        string PartnerRef,
        string PartnerTitle,
        string Origin,
        string DetailsJson,
        bool HasParentInvoice,
        bool HasParentReceipt,
        string? ParentDetailsJson = null);

    private sealed record WholesalePaymentRow(
        Guid DocumentId,
        string Method,
        decimal Amount);

    internal sealed record ParsedDocLine(
        Guid CatalogProductId,
        string ExternalId,
        string Code,
        string Sku,
        string Name,
        decimal Quantity,
        decimal Total);

    internal sealed record ParsedAccountingDoc(
        Guid Id,
        string SourceAccount,
        AccountingDocCategory Category,
        bool IsReturn,
        bool IsPos,
        DateOnly Day,
        decimal Total,
        Guid? PartnerId,
        string PartnerRef,
        string PartnerTitle,
        decimal CashAmount,
        decimal CardAmount,
        decimal BankAmount,
        string? ExplicitPaymentMethod,
        decimal DiscountAmount,
        Guid? PosOrderId,
        DateTimeOffset? CreatedAt,
        int? LocalClockHour,
        List<ParsedDocLine> Lines);

    internal sealed class DayAccumulator
    {
        public decimal GrossRevenue;
        public decimal Refunds;
        public int Orders;
        public decimal ItemsSold;
        public decimal OnlineGross;
        public decimal OnlineRefunds;
        public int OnlineOrders;
        public decimal PosGross;
        public decimal PosRefunds;
        public int PosOrders;
        public decimal WholesaleGross;
        public decimal WholesaleRefunds;
        public int WholesaleOrders;

        public decimal NetRevenue => GrossRevenue - Refunds;
        public decimal OnlineNet => OnlineGross - OnlineRefunds;
        public decimal PosNet => PosGross - PosRefunds;
        public decimal WholesaleNet => WholesaleGross - WholesaleRefunds;
    }

    internal sealed class HourAccumulator
    {
        public decimal NetRevenue;
        public int Orders;
    }

    internal sealed class ChannelAccumulator
    {
        public decimal GrossRevenue;
        public decimal Refunds;
        public int Orders;

        public decimal NetRevenue => GrossRevenue - Refunds;
    }

    internal sealed class PaymentAccumulator
    {
        public decimal Amount;
        public int Orders;
    }

    internal sealed class StatusAccumulator
    {
        public int Orders;
        public decimal Revenue;
    }

    internal sealed class ProductAccumulator
    {
        public Guid CatalogProductId = Guid.Empty;
        public string Sku = string.Empty;
        public string Name = string.Empty;
        public decimal Quantity;
        public decimal Revenue;
    }

    internal sealed class WindowMetrics
    {
        public decimal GrossRevenue;
        public decimal Refunds;
        public int RefundCount;
        public int Orders;
        public decimal ItemsSold;
        public int UniqueCustomers;
        public int CancelledOrders;
        public int UnconfirmedOnlineOrders;
        public decimal Discounts;
        public int PosLinkedPickupOrders;
        public decimal PosLinkedPickupRevenue;
        public Dictionary<DateOnly, DayAccumulator> Days { get; } = [];
        public HourAccumulator[] Hours { get; } = Enumerable.Range(0, 24).Select(_ => new HourAccumulator()).ToArray();
        public Dictionary<string, ChannelAccumulator> Channels { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, PaymentAccumulator> PaymentMethods { get; } = new(StringComparer.Ordinal);
        public Dictionary<OrderStatus, StatusAccumulator> OrderStatuses { get; } = [];
        public Dictionary<string, ProductAccumulator> Products { get; } = new(StringComparer.Ordinal);

        public decimal NetRevenue => GrossRevenue - Refunds;

        public SalesReportKpisDto ToKpisDto() => new(
            MoneyDto.Hryvnia(NetRevenue),
            MoneyDto.Hryvnia(GrossRevenue),
            MoneyDto.Hryvnia(Refunds),
            RefundCount,
            Orders,
            MoneyDto.Hryvnia(AverageCheck(NetRevenue, Orders)),
            RoundQty(ItemsSold),
            UniqueCustomers,
            CancelledOrders,
            MoneyDto.Hryvnia(Discounts));
    }

    public static async Task<Results<Ok<SalesReportDto>, ValidationProblem, ForbidHttpResult>> HandleAsync(
        string? preset,
        DateOnly? date,
        DateOnly? from,
        DateOnly? to,
        string? compare,
        string? channel,
        HttpContext http,
        [FromServices] IAuthorizationService authorization,
        [FromServices] PoliValkoDbContext db,
        [FromServices] IOrderReporting ordering,
        [FromServices] ICatalogReporting catalog,
        TimeProvider time,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";

        var nowUtc = time.GetUtcNow();
        var today = KyivTime.DateOf(nowUtc);
        var (query, errors) = ReportPeriod.Resolve(preset, date, from, to, compare, channel, today);
        if (query is null)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var accountingAuth = await authorization.AuthorizeAsync(
            http.User,
            http,
            PermissionRequirement.PolicyName([PermissionKeys.AccountingView]));
        var includesAccounting = accountingAuth.Succeeded;

        if (!includesAccounting && query.Channel is ReportChannels.Pos or ReportChannels.Wholesale)
        {
            return TypedResults.Forbid();
        }

        WindowMetrics current;
        WindowMetrics? previous;
        if (query.CompareFrom is { } cmpFrom && query.CompareTo is { } cmpTo && cmpTo.AddDays(1) == query.From)
        {
            (current, previous) = await LoadContiguousWindowsAsync(
                query.From, query.To, cmpFrom, cmpTo, query.Channel, includesAccounting, db, ordering, catalog, ct);
        }
        else
        {
            current = await LoadWindowAsync(query.From, query.To, query.Channel, includesAccounting, db, ordering, catalog, ct);
            previous = query.CompareFrom.HasValue && query.CompareTo.HasValue
                ? await LoadWindowAsync(query.CompareFrom.Value, query.CompareTo.Value, query.Channel, includesAccounting, db, ordering, catalog, ct)
                : null;
        }

        var byDay = BuildByDay(query, current, previous);
        var byHour = query.Days == 1 ? BuildByHour(current, previous) : [];
        var byChannel = BuildByChannel(query, includesAccounting, current, previous);
        var byPaymentMethod = BuildByPaymentMethod(current, previous);
        var byOrderStatus = BuildByOrderStatus(query, current, previous);
        var topProducts = await BuildTopProductsAsync(current, previous, catalog, ct);
        DateOnly? latestSaleDate = null;
        if (query.To >= today)
        {
            foreach (var (day, acc) in current.Days)
            {
                if (day <= today && acc.Orders > 0 && (latestSaleDate is null || day > latestSaleDate.Value))
                {
                    latestSaleDate = day;
                }
            }
        }
        latestSaleDate ??= await LoadLatestSaleDateAsync(today, query.Channel, includesAccounting, db, ordering, ct);
        var draftOutgoingInvoices = includesAccounting && query.Channel is ReportChannels.All or ReportChannels.Wholesale
            ? await CountDraftOutgoingInvoicesAsync(query.From, query.To, db, ct)
            : 0;

        return TypedResults.Ok(new SalesReportDto(
            query.Preset,
            query.From,
            query.To,
            query.Days,
            query.Compare,
            query.CompareFrom,
            query.CompareTo,
            query.Channel,
            includesAccounting,
            nowUtc,
            current.PosLinkedPickupOrders,
            MoneyDto.Hryvnia(current.PosLinkedPickupRevenue),
            current.ToKpisDto(),
            previous?.ToKpisDto(),
            byDay,
            byHour,
            byChannel,
            byPaymentMethod,
            byOrderStatus,
            topProducts,
            latestSaleDate,
            current.UnconfirmedOnlineOrders,
            draftOutgoingInvoices));
    }

    private static async Task<(WindowMetrics Current, WindowMetrics Previous)> LoadContiguousWindowsAsync(
        DateOnly currentFrom,
        DateOnly currentTo,
        DateOnly previousFrom,
        DateOnly previousTo,
        string channel,
        bool includesAccounting,
        PoliValkoDbContext db,
        IOrderReporting ordering,
        ICatalogReporting catalog,
        CancellationToken ct)
    {
        var includeOnline = channel is ReportChannels.All or ReportChannels.Online;
        var includePos = includesAccounting && channel is ReportChannels.All or ReportChannels.Pos;
        var includeWholesale = includesAccounting && channel is ReportChannels.All or ReportChannels.Wholesale;

        OrderReportData? allOrderData = null;
        HashSet<Guid> posLinkedOrderIds = [];
        if (includeOnline)
        {
            var spanFromUtc = KyivTime.StartOfDay(previousFrom);
            var spanToUtc = KyivTime.StartOfDay(currentTo.AddDays(1));
            allOrderData = await ordering.GetReportDataAsync(spanFromUtc, spanToUtc, ct);

            if (includesAccounting)
            {
                var candidateOrderIds = allOrderData.Orders.Select(o => o.OrderId)
                    .Concat(allOrderData.Refunds.Select(r => r.OrderId))
                    .Distinct()
                    .Select(id => id.ToString())
                    .ToArray();

                if (candidateOrderIds.Length > 0)
                {
                    var linkedStrings = await db.Database.SqlQuery<string>($"""
                        SELECT DISTINCT (d.details->'pos'->>'orderId') AS "Value"
                        FROM accounting.documents d
                        WHERE d.source_account = 'polivalko-native'
                          AND d.entity_type = 'invoice'
                          AND d.kind = 'out'
                          AND d.status = 'posted'
                          AND d.details->>'origin' = 'pos'
                          AND d.details->'pos'->>'orderId' IS NOT NULL
                          AND d.details->'pos'->>'orderId' = ANY({candidateOrderIds})
                        """).ToListAsync(ct);

                    foreach (var raw in linkedStrings)
                    {
                        if (Guid.TryParse(raw, out var parsed))
                        {
                            posLinkedOrderIds.Add(parsed);
                        }
                    }
                }
            }
        }

        List<ParsedAccountingDoc>? allParsedDocs = null;
        Dictionary<Guid, (decimal Cash, decimal Bank, decimal Card)>? wholesalePayments = null;
        ExternalCatalogResolution? catalogMatches = null;
        if (includePos || includeWholesale)
        {
            var rawDocs = await LoadAccountingDocumentsAsync(previousFrom, currentTo, includePos, includeWholesale, db, ct);
            allParsedDocs = rawDocs
                .Select(ClassifyAndParseAccountingDoc)
                .Where(d => d is not null && ((d.IsPos && includePos) || (!d.IsPos && includeWholesale)))
                .Select(d => d!)
                .ToList();

            var wholesaleDocIds = allParsedDocs.Where(d => !d.IsPos).Select(d => d.Id).ToArray();
            wholesalePayments = new Dictionary<Guid, (decimal Cash, decimal Bank, decimal Card)>();
            if (wholesaleDocIds.Length > 0)
            {
                var payRows = await db.Database.SqlQuery<WholesalePaymentRow>($"""
                    SELECT document_id,
                           lower(coalesce(method, '')) AS method,
                           coalesce(sum(amount), 0) AS amount
                    FROM accounting.invoice_payments
                    WHERE document_id = ANY({wholesaleDocIds})
                    GROUP BY document_id, lower(coalesce(method, ''))
                    """).ToListAsync(ct);

                foreach (var row in payRows)
                {
                    var currentPair = wholesalePayments.GetValueOrDefault(row.DocumentId);
                    if (row.Method == "cash") currentPair.Cash += row.Amount;
                    else if (row.Method == "bank") currentPair.Bank += row.Amount;
                    else if (row.Method is "card" or "terminal" or "card_pos" or "pos") currentPair.Card += row.Amount;
                    wholesalePayments[row.DocumentId] = currentPair;
                }
            }

            catalogMatches = await ResolveExternalCatalogMatchesAsync(allParsedDocs, catalog, ct);
        }

        var splitUtc = KyivTime.StartOfDay(currentFrom);
        var currentMetrics = BuildWindowFromPreloaded(
            currentFrom == currentTo,
            channel,
            allOrderData is null
                ? null
                : PartitionOrderData(allOrderData, splitUtc, isCurrent: true),
            posLinkedOrderIds,
            allParsedDocs?.Where(d => d.Day >= currentFrom && d.Day <= currentTo).ToList(),
            wholesalePayments,
            catalogMatches);

        var previousMetrics = BuildWindowFromPreloaded(
            previousFrom == previousTo,
            channel,
            allOrderData is null
                ? null
                : PartitionOrderData(allOrderData, splitUtc, isCurrent: false),
            posLinkedOrderIds,
            allParsedDocs?.Where(d => d.Day >= previousFrom && d.Day <= previousTo).ToList(),
            wholesalePayments,
            catalogMatches);

        return (currentMetrics, previousMetrics);
    }

    private static OrderReportData PartitionOrderData(OrderReportData all, DateTimeOffset splitUtc, bool isCurrent)
    {
        var orders = all.Orders
            .Where(o => isCurrent ? o.CreatedAt >= splitUtc : o.CreatedAt < splitUtc)
            .ToList();
        var orderIds = orders.Select(o => o.OrderId).ToHashSet();
        var items = all.Items.Where(i => orderIds.Contains(i.OrderId)).ToList();
        var refunds = all.Refunds
            .Where(r => isCurrent ? r.CompletedAt >= splitUtc : r.CompletedAt < splitUtc)
            .ToList();
        return new OrderReportData(orders, items, refunds);
    }

    private static WindowMetrics BuildWindowFromPreloaded(
        bool isSingleDay,
        string channel,
        OrderReportData? orderData,
        HashSet<Guid> posLinkedOrderIds,
        List<ParsedAccountingDoc>? parsedDocs,
        Dictionary<Guid, (decimal Cash, decimal Bank, decimal Card)>? wholesalePayments,
        ExternalCatalogResolution? catalogMatches)
    {
        var metrics = new WindowMetrics();
        var uniqueOnlinePhones = new HashSet<string>(StringComparer.Ordinal);
        var uniqueNamedPartners = new HashSet<string>(StringComparer.Ordinal);
        var walkInSalesCount = 0;

        if (orderData is not null)
        {
            if (channel == ReportChannels.Online && posLinkedOrderIds.Count > 0)
            {
                foreach (var excluded in orderData.Orders.Where(o => posLinkedOrderIds.Contains(o.OrderId)))
                {
                    var excludedRecognized = IsRecognized(excluded.Status);
                    if (excludedRecognized) metrics.PosLinkedPickupOrders++;
                    if (excludedRecognized || excluded.CountRevenueWhenCancelled) metrics.PosLinkedPickupRevenue += excluded.Total;
                }
            }

            var orders = orderData.Orders.Where(o => !posLinkedOrderIds.Contains(o.OrderId)).ToList();
            var items = orderData.Items.Where(i => !posLinkedOrderIds.Contains(i.OrderId)).ToList();
            var refunds = orderData.Refunds.Where(r => !posLinkedOrderIds.Contains(r.OrderId)).ToList();

            var orderDayById = new Dictionary<Guid, DateOnly>(orders.Count);
            var onlineChannel = GetOrAdd(metrics.Channels, ReportChannels.Online);

            foreach (var order in orders)
            {
                var local = KyivTime.ToLocal(order.CreatedAt);
                var day = DateOnly.FromDateTime(local.DateTime);
                orderDayById[order.OrderId] = day;

                var statusAcc = GetOrAdd(metrics.OrderStatuses, order.Status);
                statusAcc.Orders++;
                statusAcc.Revenue += order.Total;

                if (order.Status == OrderStatus.Cancelled) metrics.CancelledOrders++;
                else if (order.Status is OrderStatus.New or OrderStatus.AwaitingConfirmation or OrderStatus.AwaitingPayment) metrics.UnconfirmedOnlineOrders++;

                var counted = IsRecognized(order.Status);
                var countsForGross = counted || order.CountRevenueWhenCancelled;

                if (counted)
                {
                    metrics.Orders++;
                    onlineChannel.Orders++;
                    if (!string.IsNullOrWhiteSpace(order.CustomerPhone))
                    {
                        var phoneKey = PhoneNumber.TryNormalizeUa(order.CustomerPhone, out var normalizedPhone)
                            ? normalizedPhone
                            : order.CustomerPhone.Trim();
                        uniqueOnlinePhones.Add(phoneKey);
                    }

                    var dayAcc = GetOrAdd(metrics.Days, day);
                    dayAcc.Orders++;
                    dayAcc.OnlineOrders++;
                    if (isSingleDay) metrics.Hours[local.Hour].Orders++;
                }

                if (countsForGross)
                {
                    metrics.GrossRevenue += order.Total;
                    onlineChannel.GrossRevenue += order.Total;
                    var dayAcc = GetOrAdd(metrics.Days, day);
                    dayAcc.GrossRevenue += order.Total;
                    dayAcc.OnlineGross += order.Total;
                    if (isSingleDay) metrics.Hours[local.Hour].NetRevenue += order.Total;

                    var payMethod = MapOnlinePaymentMethod(order.PaymentMethod);
                    var payAcc = GetOrAdd(metrics.PaymentMethods, payMethod);
                    payAcc.Amount += order.Total;
                    if (counted) payAcc.Orders++;
                }
            }

            foreach (var item in items)
            {
                metrics.ItemsSold += item.Quantity;
                if (orderDayById.TryGetValue(item.OrderId, out var day))
                {
                    GetOrAdd(metrics.Days, day).ItemsSold += item.Quantity;
                }

                var prodKey = CatalogProductKey(item.ProductId);
                var prod = GetOrAdd(metrics.Products, prodKey);
                prod.CatalogProductId = item.ProductId;
                if (string.IsNullOrEmpty(prod.Sku)) prod.Sku = item.Sku;
                if (string.IsNullOrEmpty(prod.Name)) prod.Name = item.Name;
                prod.Quantity += item.Quantity;
                prod.Revenue += item.LineTotal;
            }

            foreach (var refund in refunds)
            {
                var local = KyivTime.ToLocal(refund.CompletedAt);
                var day = DateOnly.FromDateTime(local.DateTime);

                metrics.Refunds += refund.Amount;
                metrics.RefundCount++;
                onlineChannel.Refunds += refund.Amount;

                var dayAcc = GetOrAdd(metrics.Days, day);
                dayAcc.Refunds += refund.Amount;
                dayAcc.OnlineRefunds += refund.Amount;
                if (isSingleDay) metrics.Hours[local.Hour].NetRevenue -= refund.Amount;

                var payMethod = MapOnlinePaymentMethod(refund.OrderPaymentMethod);
                GetOrAdd(metrics.PaymentMethods, payMethod).Amount -= refund.Amount;

                foreach (var line in refund.Lines)
                {
                    metrics.ItemsSold -= line.Quantity;
                    dayAcc.ItemsSold -= line.Quantity;

                    var prodKey = CatalogProductKey(line.ProductId);
                    var prod = GetOrAdd(metrics.Products, prodKey);
                    prod.CatalogProductId = line.ProductId;
                    if (string.IsNullOrEmpty(prod.Sku)) prod.Sku = line.Sku;
                    if (string.IsNullOrEmpty(prod.Name)) prod.Name = line.Name;
                    prod.Quantity -= line.Quantity;
                    prod.Revenue -= line.Amount;
                }
            }
        }

        if (parsedDocs is not null && wholesalePayments is not null && catalogMatches is not null)
        {
            foreach (var doc in parsedDocs)
            {
                var channelKey = doc.IsPos ? ReportChannels.Pos : ReportChannels.Wholesale;
                var channelAcc = GetOrAdd(metrics.Channels, channelKey);
                var dayAcc = GetOrAdd(metrics.Days, doc.Day);
                var docHour = isSingleDay ? ResolveDocumentHour(doc) : 0;

                if (!doc.IsReturn)
                {
                    metrics.Orders++;
                    metrics.GrossRevenue += doc.Total;
                    metrics.Discounts += doc.DiscountAmount;
                    channelAcc.Orders++;
                    channelAcc.GrossRevenue += doc.Total;

                    dayAcc.Orders++;
                    dayAcc.GrossRevenue += doc.Total;
                    if (doc.IsPos)
                    {
                        dayAcc.PosOrders++;
                        dayAcc.PosGross += doc.Total;
                        if (doc.PosOrderId.HasValue)
                        {
                            metrics.PosLinkedPickupOrders++;
                            metrics.PosLinkedPickupRevenue += doc.Total;
                        }
                    }
                    else
                    {
                        dayAcc.WholesaleOrders++;
                        dayAcc.WholesaleGross += doc.Total;
                    }

                    if (isSingleDay)
                    {
                        metrics.Hours[docHour].Orders++;
                        metrics.Hours[docHour].NetRevenue += doc.Total;
                    }

                    TrackCustomer(doc, uniqueNamedPartners, ref walkInSalesCount);
                    AllocateDocumentPayments(doc, isReturn: false, wholesalePayments, metrics.PaymentMethods);
                    foreach (var line in doc.Lines)
                    {
                        metrics.ItemsSold += line.Quantity;
                        dayAcc.ItemsSold += line.Quantity;
                        AccumulateAccountingLine(doc, line, isReturn: false, catalogMatches, metrics.Products);
                    }
                }
                else
                {
                    metrics.Refunds += doc.Total;
                    metrics.RefundCount++;
                    channelAcc.Refunds += doc.Total;

                    dayAcc.Refunds += doc.Total;
                    if (doc.IsPos) dayAcc.PosRefunds += doc.Total;
                    else dayAcc.WholesaleRefunds += doc.Total;

                    if (isSingleDay) metrics.Hours[docHour].NetRevenue -= doc.Total;

                    AllocateDocumentPayments(doc, isReturn: true, wholesalePayments, metrics.PaymentMethods);
                    foreach (var line in doc.Lines)
                    {
                        metrics.ItemsSold -= line.Quantity;
                        dayAcc.ItemsSold -= line.Quantity;
                        AccumulateAccountingLine(doc, line, isReturn: true, catalogMatches, metrics.Products);
                    }
                }
            }
        }

        metrics.UniqueCustomers = uniqueOnlinePhones.Count + uniqueNamedPartners.Count + walkInSalesCount;
        return metrics;
    }

    private static async Task<WindowMetrics> LoadWindowAsync(
        DateOnly from,
        DateOnly to,
        string channel,
        bool includesAccounting,
        PoliValkoDbContext db,
        IOrderReporting ordering,
        ICatalogReporting catalog,
        CancellationToken ct)
    {
        var includeOnline = channel is ReportChannels.All or ReportChannels.Online;
        var includePos = includesAccounting && channel is ReportChannels.All or ReportChannels.Pos;
        var includeWholesale = includesAccounting && channel is ReportChannels.All or ReportChannels.Wholesale;

        OrderReportData? orderData = null;
        HashSet<Guid> posLinkedOrderIds = [];
        if (includeOnline)
        {
            var fromUtc = KyivTime.StartOfDay(from);
            var toUtc = KyivTime.StartOfDay(to.AddDays(1));
            orderData = await ordering.GetReportDataAsync(fromUtc, toUtc, ct);

            if (includesAccounting)
            {
                var candidateOrderIds = orderData.Orders.Select(o => o.OrderId)
                    .Concat(orderData.Refunds.Select(r => r.OrderId))
                    .Distinct()
                    .Select(id => id.ToString())
                    .ToArray();

                if (candidateOrderIds.Length > 0)
                {
                    var linkedStrings = await db.Database.SqlQuery<string>($"""
                        SELECT DISTINCT (d.details->'pos'->>'orderId') AS "Value"
                        FROM accounting.documents d
                        WHERE d.source_account = 'polivalko-native'
                          AND d.entity_type = 'invoice'
                          AND d.kind = 'out'
                          AND d.status = 'posted'
                          AND d.details->>'origin' = 'pos'
                          AND d.details->'pos'->>'orderId' IS NOT NULL
                          AND d.details->'pos'->>'orderId' = ANY({candidateOrderIds})
                        """).ToListAsync(ct);

                    foreach (var raw in linkedStrings)
                    {
                        if (Guid.TryParse(raw, out var parsed))
                        {
                            posLinkedOrderIds.Add(parsed);
                        }
                    }
                }
            }
        }

        List<ParsedAccountingDoc>? parsedDocs = null;
        Dictionary<Guid, (decimal Cash, decimal Bank, decimal Card)>? wholesalePayments = null;
        ExternalCatalogResolution? catalogMatches = null;
        if (includePos || includeWholesale)
        {
            var rawDocs = await LoadAccountingDocumentsAsync(from, to, includePos, includeWholesale, db, ct);
            parsedDocs = rawDocs
                .Select(ClassifyAndParseAccountingDoc)
                .Where(d => d is not null && ((d.IsPos && includePos) || (!d.IsPos && includeWholesale)))
                .Select(d => d!)
                .ToList();

            var wholesaleDocIds = parsedDocs.Where(d => !d.IsPos).Select(d => d.Id).ToArray();
            wholesalePayments = new Dictionary<Guid, (decimal Cash, decimal Bank, decimal Card)>();
            if (wholesaleDocIds.Length > 0)
            {
                var payRows = await db.Database.SqlQuery<WholesalePaymentRow>($"""
                    SELECT document_id,
                           lower(coalesce(method, '')) AS method,
                           coalesce(sum(amount), 0) AS amount
                    FROM accounting.invoice_payments
                    WHERE document_id = ANY({wholesaleDocIds})
                    GROUP BY document_id, lower(coalesce(method, ''))
                    """).ToListAsync(ct);

                foreach (var row in payRows)
                {
                    var currentPair = wholesalePayments.GetValueOrDefault(row.DocumentId);
                    if (row.Method == "cash") currentPair.Cash += row.Amount;
                    else if (row.Method == "bank") currentPair.Bank += row.Amount;
                    else if (row.Method is "card" or "terminal" or "card_pos" or "pos") currentPair.Card += row.Amount;
                    wholesalePayments[row.DocumentId] = currentPair;
                }
            }

            catalogMatches = await ResolveExternalCatalogMatchesAsync(parsedDocs, catalog, ct);
        }

        return BuildWindowFromPreloaded(
            from == to,
            channel,
            orderData,
            posLinkedOrderIds,
            parsedDocs,
            wholesalePayments,
            catalogMatches);
    }

    private static bool IsRecognized(OrderStatus status) => status is
        OrderStatus.Confirmed
        or OrderStatus.Paid
        or OrderStatus.Shipped
        or OrderStatus.ReadyForPickup
        or OrderStatus.Completed;

    private static string MapOnlinePaymentMethod(PaymentMethod method) => method switch
    {
        PaymentMethod.Card => "online_card",
        PaymentMethod.BankTransfer => "bank_transfer",
        PaymentMethod.CashOnDelivery => "cod",
        PaymentMethod.PayOnPickup => "pay_on_pickup",
        _ => "other",
    };

    private static bool HasChannelActivity(ChannelAccumulator? acc) =>
        acc is not null && (acc.Orders > 0 || acc.GrossRevenue != 0m || acc.Refunds != 0m);

    private static decimal AverageCheck(decimal netRevenue, int orders) =>
        orders > 0 ? Math.Round(netRevenue / orders, 2, MidpointRounding.AwayFromZero) : 0m;

    private static decimal SharePercent(decimal value, decimal positiveTotal) =>
        positiveTotal > 0m && value > 0m
            ? Math.Round(value / positiveTotal * 100m, 1, MidpointRounding.AwayFromZero)
            : 0m;

    private static decimal RoundQty(decimal value) =>
        Math.Round(value, 3, MidpointRounding.AwayFromZero);

    private static TValue GetOrAdd<TKey, TValue>(Dictionary<TKey, TValue> map, TKey key)
        where TKey : notnull
        where TValue : new()
    {
        if (!map.TryGetValue(key, out var value))
        {
            value = new TValue();
            map[key] = value;
        }

        return value;
    }
}
