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

internal static class GetSalesReport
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

    private sealed class DayAccumulator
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

    private sealed class HourAccumulator
    {
        public decimal NetRevenue;
        public int Orders;
    }

    private sealed class ChannelAccumulator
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

    private sealed class StatusAccumulator
    {
        public int Orders;
        public decimal Revenue;
    }

    private sealed class ProductAccumulator
    {
        public Guid CatalogProductId = Guid.Empty;
        public string Sku = string.Empty;
        public string Name = string.Empty;
        public decimal Quantity;
        public decimal Revenue;
    }

    private sealed class WindowMetrics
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

        var current = await LoadWindowAsync(query.From, query.To, query.Channel, includesAccounting, db, ordering, catalog, ct);
        WindowMetrics? previous = query.CompareFrom.HasValue && query.CompareTo.HasValue
            ? await LoadWindowAsync(query.CompareFrom.Value, query.CompareTo.Value, query.Channel, includesAccounting, db, ordering, catalog, ct)
            : null;

        var byDay = BuildByDay(query, current, previous);
        var byHour = query.Days == 1 ? BuildByHour(current, previous) : [];
        var byChannel = BuildByChannel(query, includesAccounting, current, previous);
        var byPaymentMethod = BuildByPaymentMethod(current, previous);
        var byOrderStatus = BuildByOrderStatus(query, current, previous);
        var topProducts = await BuildTopProductsAsync(current, previous, catalog, ct);
        var latestSaleDate = await LoadLatestSaleDateAsync(today, query.Channel, includesAccounting, db, ordering, ct);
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
        var metrics = new WindowMetrics();
        var isSingleDay = from == to;

        var includeOnline = channel is ReportChannels.All or ReportChannels.Online;
        var includePos = includesAccounting && channel is ReportChannels.All or ReportChannels.Pos;
        var includeWholesale = includesAccounting && channel is ReportChannels.All or ReportChannels.Wholesale;

        var uniqueOnlinePhones = new HashSet<string>(StringComparer.Ordinal);
        var uniqueNamedPartners = new HashSet<string>(StringComparer.Ordinal);
        var walkInSalesCount = 0;

        if (includeOnline)
        {
            var fromUtc = KyivTime.StartOfDay(from);
            var toUtc = KyivTime.StartOfDay(to.AddDays(1));
            var orderData = await ordering.GetReportDataAsync(fromUtc, toUtc, ct);

            HashSet<Guid> posLinkedOrderIds = [];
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

            if (channel == ReportChannels.Online && posLinkedOrderIds.Count > 0)
            {
                foreach (var excluded in orderData.Orders.Where(o => posLinkedOrderIds.Contains(o.OrderId)))
                {
                    var excludedRecognized = IsRecognized(excluded.Status);
                    if (excludedRecognized)
                    {
                        metrics.PosLinkedPickupOrders++;
                    }
                    if (excludedRecognized || excluded.CountRevenueWhenCancelled)
                    {
                        metrics.PosLinkedPickupRevenue += excluded.Total;
                    }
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

                if (order.Status == OrderStatus.Cancelled)
                {
                    metrics.CancelledOrders++;
                }
                else if (order.Status is OrderStatus.New or OrderStatus.AwaitingConfirmation or OrderStatus.AwaitingPayment)
                {
                    metrics.UnconfirmedOnlineOrders++;
                }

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

                    if (isSingleDay)
                    {
                        metrics.Hours[local.Hour].Orders++;
                    }
                }

                if (countsForGross)
                {
                    metrics.GrossRevenue += order.Total;
                    onlineChannel.GrossRevenue += order.Total;

                    var dayAcc = GetOrAdd(metrics.Days, day);
                    dayAcc.GrossRevenue += order.Total;
                    dayAcc.OnlineGross += order.Total;

                    if (isSingleDay)
                    {
                        metrics.Hours[local.Hour].NetRevenue += order.Total;
                    }

                    var payMethod = MapOnlinePaymentMethod(order.PaymentMethod);
                    var payAcc = GetOrAdd(metrics.PaymentMethods, payMethod);
                    payAcc.Amount += order.Total;
                    if (counted)
                    {
                        payAcc.Orders++;
                    }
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

                if (isSingleDay)
                {
                    metrics.Hours[local.Hour].NetRevenue -= refund.Amount;
                }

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

        if (includePos || includeWholesale)
        {
            var rawDocs = await LoadAccountingDocumentsAsync(from, to, db, ct);

            var parsedDocs = rawDocs
                .Select(ClassifyAndParseAccountingDoc)
                .Where(d => d is not null && ((d.IsPos && includePos) || (!d.IsPos && includeWholesale)))
                .Select(d => d!)
                .ToList();

            var wholesaleDocIds = parsedDocs.Where(d => !d.IsPos).Select(d => d.Id).ToArray();
            var wholesalePayments = new Dictionary<Guid, (decimal Cash, decimal Bank, decimal Card)>();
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
                    if (row.Method == "cash")
                    {
                        currentPair.Cash += row.Amount;
                    }
                    else if (row.Method == "bank")
                    {
                        currentPair.Bank += row.Amount;
                    }
                    else if (row.Method is "card" or "terminal" or "card_pos" or "pos")
                    {
                        currentPair.Card += row.Amount;
                    }

                    wholesalePayments[row.DocumentId] = currentPair;
                }
            }

            var catalogMatches = await ResolveExternalCatalogMatchesAsync(parsedDocs, catalog, ct);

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
                    if (doc.IsPos)
                    {
                        dayAcc.PosRefunds += doc.Total;
                    }
                    else
                    {
                        dayAcc.WholesaleRefunds += doc.Total;
                    }

                    if (isSingleDay)
                    {
                        metrics.Hours[docHour].NetRevenue -= doc.Total;
                    }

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

    private static List<SalesReportDayDto> BuildByDay(ResolvedReportQuery query, WindowMetrics current, WindowMetrics? previous)
    {
        var result = new List<SalesReportDayDto>(query.Days);
        for (var i = 0; i < query.Days; i++)
        {
            var date = query.From.AddDays(i);
            var cur = current.Days.GetValueOrDefault(date);
            var net = cur?.NetRevenue ?? 0m;
            var gross = cur?.GrossRevenue ?? 0m;
            var refunds = cur?.Refunds ?? 0m;
            var orders = cur?.Orders ?? 0;
            var items = cur?.ItemsSold ?? 0m;

            DateOnly? compareDate = query.CompareFrom?.AddDays(i);
            MoneyDto? compareNet = null;
            int? compareOrders = null;
            MoneyDto? compareAvg = null;

            if (previous is not null && compareDate is { } cDate)
            {
                var prev = previous.Days.GetValueOrDefault(cDate);
                var pNet = prev?.NetRevenue ?? 0m;
                var pOrders = prev?.Orders ?? 0;
                compareNet = MoneyDto.Hryvnia(pNet);
                compareOrders = pOrders;
                compareAvg = MoneyDto.Hryvnia(AverageCheck(pNet, pOrders));
            }

            result.Add(new SalesReportDayDto(
                date,
                MoneyDto.Hryvnia(net),
                MoneyDto.Hryvnia(gross),
                MoneyDto.Hryvnia(refunds),
                orders,
                MoneyDto.Hryvnia(AverageCheck(net, orders)),
                RoundQty(items),
                MoneyDto.Hryvnia(cur?.OnlineNet ?? 0m),
                MoneyDto.Hryvnia(cur?.PosNet ?? 0m),
                MoneyDto.Hryvnia(cur?.WholesaleNet ?? 0m),
                cur?.OnlineOrders ?? 0,
                cur?.PosOrders ?? 0,
                cur?.WholesaleOrders ?? 0,
                compareDate,
                compareNet,
                compareOrders,
                compareAvg));
        }

        return result;
    }

    private static List<SalesReportHourDto> BuildByHour(WindowMetrics current, WindowMetrics? previous)
    {
        var result = new List<SalesReportHourDto>(24);
        for (var hour = 0; hour < 24; hour++)
        {
            var cur = current.Hours[hour];
            var prev = previous?.Hours[hour];
            result.Add(new SalesReportHourDto(
                hour,
                MoneyDto.Hryvnia(cur.NetRevenue),
                cur.Orders,
                prev is null ? null : MoneyDto.Hryvnia(prev.NetRevenue),
                prev?.Orders));
        }

        return result;
    }

    private static List<SalesReportChannelDto> BuildByChannel(
        ResolvedReportQuery query,
        bool includesAccounting,
        WindowMetrics current,
        WindowMetrics? previous)
    {
        List<string> channels = query.Channel switch
        {
            ReportChannels.Online => [ReportChannels.Online],
            ReportChannels.Pos => [ReportChannels.Pos],
            ReportChannels.Wholesale => [ReportChannels.Wholesale],
            _ when !includesAccounting => [ReportChannels.Online],
            _ => [ReportChannels.Online, ReportChannels.Pos, ReportChannels.Wholesale],
        };

        var selected = channels
            .Where(ch =>
            {
                if (query.Channel != ReportChannels.All) return true;
                if (ch is ReportChannels.Online or ReportChannels.Pos) return true;
                var cur = current.Channels.GetValueOrDefault(ch);
                var prev = previous?.Channels.GetValueOrDefault(ch);
                return HasChannelActivity(cur) || HasChannelActivity(prev);
            })
            .ToList();

        var positiveTotal = selected
            .Select(ch => current.Channels.GetValueOrDefault(ch)?.NetRevenue ?? 0m)
            .Where(v => v > 0m)
            .Sum();

        return selected
            .Select(ch =>
            {
                var cur = current.Channels.GetValueOrDefault(ch);
                var prev = previous?.Channels.GetValueOrDefault(ch);
                var net = cur?.NetRevenue ?? 0m;
                var gross = cur?.GrossRevenue ?? 0m;
                var refunds = cur?.Refunds ?? 0m;
                var orders = cur?.Orders ?? 0;
                return new SalesReportChannelDto(
                    ch,
                    MoneyDto.Hryvnia(net),
                    MoneyDto.Hryvnia(gross),
                    MoneyDto.Hryvnia(refunds),
                    orders,
                    MoneyDto.Hryvnia(AverageCheck(net, orders)),
                    SharePercent(net, positiveTotal),
                    previous is null ? null : MoneyDto.Hryvnia(prev?.NetRevenue ?? 0m),
                    previous is null ? null : (prev?.Orders ?? 0));
            })
            .ToList();
    }

    private static List<SalesReportPaymentMethodDto> BuildByPaymentMethod(WindowMetrics current, WindowMetrics? previous)
    {
        var activeMethods = PaymentMethodOrder
            .Where(m =>
            {
                var cur = current.PaymentMethods.GetValueOrDefault(m);
                var prev = previous?.PaymentMethods.GetValueOrDefault(m);
                return (cur is not null && (cur.Amount != 0m || cur.Orders > 0))
                    || (prev is not null && (prev.Amount != 0m || prev.Orders > 0));
            })
            .ToList();

        var positiveTotal = activeMethods
            .Select(m => current.PaymentMethods.GetValueOrDefault(m)?.Amount ?? 0m)
            .Where(v => v > 0m)
            .Sum();

        return activeMethods
            .Select(m =>
            {
                var cur = current.PaymentMethods.GetValueOrDefault(m);
                var prev = previous?.PaymentMethods.GetValueOrDefault(m);
                var amount = cur?.Amount ?? 0m;
                var orders = cur?.Orders ?? 0;
                return new SalesReportPaymentMethodDto(
                    m,
                    MoneyDto.Hryvnia(amount),
                    orders,
                    SharePercent(amount, positiveTotal),
                    previous is null ? null : MoneyDto.Hryvnia(prev?.Amount ?? 0m),
                    previous is null ? null : (prev?.Orders ?? 0));
            })
            .OrderByDescending(x => decimal.Parse(x.Amount.Value, CultureInfo.InvariantCulture))
            .ThenBy(x => Array.IndexOf(PaymentMethodOrder, x.Method))
            .ToList();
    }

    private static List<SalesReportOrderStatusDto> BuildByOrderStatus(
        ResolvedReportQuery query,
        WindowMetrics current,
        WindowMetrics? previous)
    {
        if (query.Channel is ReportChannels.Pos or ReportChannels.Wholesale)
        {
            return [];
        }

        var statuses = (previous is null
                ? current.OrderStatuses.Keys.AsEnumerable()
                : current.OrderStatuses.Keys.Concat(previous.OrderStatuses.Keys))
            .Distinct()
            .OrderBy(s => s)
            .ToList();

        return statuses
            .Select(status =>
            {
                var cur = current.OrderStatuses.GetValueOrDefault(status);
                var prev = previous?.OrderStatuses.GetValueOrDefault(status);
                return new SalesReportOrderStatusDto(
                    status,
                    cur?.Orders ?? 0,
                    MoneyDto.Hryvnia(cur?.Revenue ?? 0m),
                    previous is null ? null : (prev?.Orders ?? 0),
                    previous is null ? null : MoneyDto.Hryvnia(prev?.Revenue ?? 0m));
            })
            .ToList();
    }

    private static async Task<List<SalesReportTopProductDto>> BuildTopProductsAsync(
        WindowMetrics current,
        WindowMetrics? previous,
        ICatalogReporting catalog,
        CancellationToken ct)
    {
        var top = current.Products
            .Where(kv => kv.Value.Quantity > 0m || kv.Value.Revenue > 0m)
            .OrderByDescending(kv => kv.Value.Revenue)
            .ThenByDescending(kv => kv.Value.Quantity)
            .ThenBy(kv => kv.Value.Sku, StringComparer.Ordinal)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Take(10)
            .ToList();

        if (top.Count == 0)
        {
            return [];
        }

        var ids = top
            .Select(kv => kv.Value.CatalogProductId)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        var cards = ids.Count > 0
            ? (await catalog.GetProductCardsAsync(ids, ct)).ToDictionary(c => c.Id)
            : [];

        return top
            .Select(kv =>
            {
                var key = kv.Key;
                var cur = kv.Value;
                var card = cur.CatalogProductId != Guid.Empty ? cards.GetValueOrDefault(cur.CatalogProductId) : null;
                var sku = !string.IsNullOrWhiteSpace(card?.Sku) ? card.Sku : cur.Sku;
                var name = !string.IsNullOrWhiteSpace(card?.Name)
                    ? card.Name
                    : !string.IsNullOrWhiteSpace(cur.Name) ? cur.Name : sku;
                var prev = previous?.Products.GetValueOrDefault(key);

                return new SalesReportTopProductDto(
                    cur.CatalogProductId,
                    sku,
                    name,
                    RoundQty(cur.Quantity),
                    MoneyDto.Hryvnia(cur.Revenue),
                    previous is null ? null : RoundQty(prev?.Quantity ?? 0m),
                    previous is null ? null : MoneyDto.Hryvnia(prev?.Revenue ?? 0m));
            })
            .ToList();
    }

    private static Task<List<AccountingDocRow>> LoadAccountingDocumentsAsync(
        DateOnly from,
        DateOnly to,
        PoliValkoDbContext db,
        CancellationToken ct) =>
        db.Database.SqlQuery<AccountingDocRow>($"""
            SELECT d.id,
                   d.source_account,
                   d.source_id,
                   d.entity_type,
                   coalesce(d.kind, '') AS kind,
                   coalesce(d.status, '') AS status,
                   coalesce(d.currency, '') AS currency,
                   coalesce(d.parent_ref, '') AS parent_ref,
                   coalesce(d.parent_kind, '') AS parent_kind,
                   d.day,
                   d.total,
                   d.native_partner_id AS partner_id,
                   coalesce(d.partner_ref, '') AS partner_ref,
                   coalesce(d.partner_title, '') AS partner_title,
                   coalesce(d.details->>'origin', '') AS origin,
                   d.details::text AS details_json,
                   CASE
                       WHEN d.entity_type = 'receipt' THEN EXISTS (
                           SELECT 1
                           FROM accounting.documents i
                           WHERE i.source_account = d.source_account
                             AND lower(i.source_id) = lower(coalesce(
                                 nullif(btrim(d.parent_ref), ''),
                                 CASE jsonb_typeof(d.details->'parent_document')
                                     WHEN 'string' THEN nullif(btrim(d.details->>'parent_document'), '')
                                     WHEN 'number' THEN d.details->>'parent_document'
                                     WHEN 'object' THEN nullif(coalesce(
                                         nullif(btrim(d.details->'parent_document'->>'external_id'), ''),
                                         btrim(d.details->'parent_document'->>'id')
                                     ), '')
                                 END
                             ))
                             AND i.entity_type = 'invoice'
                             AND lower(btrim(coalesce(nullif(i.kind, ''), i.details->>'type', ''))) IN (
                                 'out', '3', 'sale', 'salesinvoice', 'outgoinginvoice',
                                 'видаткова накладна', 'видаткованакладна'
                             )
                             AND lower(btrim(coalesce(nullif(i.status, ''), i.details->>'status', ''))) IN (
                                 'active', 'активна', 'активний', 'posted'
                             )
                             AND lower(btrim(coalesce(i.details->>'status', ''))) NOT IN (
                                 'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                                 'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                             )
                       )
                       ELSE false
                   END AS has_parent_invoice,
                   parent_rcpt.details_json IS NOT NULL AS has_parent_receipt,
                   parent_rcpt.details_json AS parent_details_json
            FROM accounting.documents d
            LEFT JOIN LATERAL (
                SELECT r.details::text AS details_json
                FROM accounting.documents r
                WHERE d.entity_type = 'customerReturn'
                  AND r.source_account = d.source_account
                  AND lower(r.source_id) = lower(coalesce(
                      nullif(btrim(d.parent_ref), ''),
                      CASE jsonb_typeof(d.details->'parent_document')
                          WHEN 'string' THEN nullif(btrim(d.details->>'parent_document'), '')
                          WHEN 'number' THEN d.details->>'parent_document'
                          WHEN 'object' THEN nullif(coalesce(
                              nullif(btrim(d.details->'parent_document'->>'external_id'), ''),
                              btrim(d.details->'parent_document'->>'id')
                          ), '')
                      END
                  ))
                  AND r.entity_type = 'receipt'
                LIMIT 1
            ) parent_rcpt ON true
            WHERE d.day >= {from}
              AND d.day <= {to}
              AND d.entity_type IN ('invoice', 'customerReturn', 'receipt')
              AND lower(btrim(coalesce(d.status, ''))) NOT IN (
                  'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                  'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
              )
              AND NOT (
                  d.entity_type = 'invoice'
                  AND lower(btrim(coalesce(d.kind, ''))) IN (
                      'in', '2', 'order', '17', '18', 'supplierreturn', 'purchaseinvoice', 'incominginvoice'
                  )
              )
            """).ToListAsync(ct);

    private static async Task<DateOnly?> LoadLatestSaleDateAsync(
        DateOnly today,
        string channel,
        bool includesAccounting,
        PoliValkoDbContext db,
        IOrderReporting ordering,
        CancellationToken ct)
    {
        var includeOnline = channel is ReportChannels.All or ReportChannels.Online;
        var includePos = includesAccounting && channel is ReportChannels.All or ReportChannels.Pos;
        var includeWholesale = includesAccounting && channel is ReportChannels.All or ReportChannels.Wholesale;

        DateOnly? latest = null;

        if (includeOnline)
        {
            var latestOrderAt = await ordering.GetLatestRecognizedOrderAtAsync(KyivTime.StartOfDay(today.AddDays(1)), ct);
            if (latestOrderAt is { } at)
            {
                latest = KyivTime.DateOf(at);
            }
        }

        if (includePos || includeWholesale)
        {
            var accountingDays = await db.Database.SqlQuery<DateOnly>($"""
                SELECT d.day AS "Value"
                FROM accounting.documents d
                WHERE d.day IS NOT NULL
                  AND d.day <= {today}
                  AND (
                      d.total IS NOT NULL
                      OR nullif(btrim(coalesce(d.details->'raw'->>'total', d.details->>'total', '')), '') IS NOT NULL
                  )
                  AND d.entity_type IN ('invoice', 'receipt')
                  AND lower(btrim(coalesce(d.currency, ''))) IN ('', '0', 'uah', '980')
                  AND lower(btrim(coalesce(d.details->'raw'->>'currency_iso', d.details->>'currency_iso', ''))) IN ('', '0', 'uah', '980')
                  AND NOT (
                      d.entity_type = 'invoice'
                      AND lower(btrim(coalesce(d.kind, ''))) IN (
                          'in', '2', 'order', '17', '18', 'supplierreturn', 'purchaseinvoice', 'incominginvoice'
                      )
                  )
                  AND (
                      (
                          lower(d.source_account) = 'polivalko-native'
                          AND lower(btrim(coalesce(d.status, ''))) = 'posted'
                          AND (
                              (d.entity_type = 'invoice' AND lower(btrim(coalesce(d.kind, ''))) = 'out')
                              OR (d.entity_type = 'receipt' AND lower(btrim(coalesce(d.kind, ''))) IN (
                                  '', 'out', 'sale', '6', 'cash', 'receipt', 'salereceipt', 'salebyreceipt',
                                  'продаж по чеку', 'продажа по чеку', 'продажпочеку', 'продажапочеку'
                              ))
                          )
                      )
                      OR (
                          lower(d.source_account) <> 'polivalko-native'
                          AND lower(btrim(coalesce(d.status, ''))) NOT IN (
                              'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                              'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                          )
                          AND lower(btrim(coalesce(d.details->'raw'->>'status', d.details->>'status', ''))) NOT IN (
                              'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                              'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                          )
                          AND lower(btrim(coalesce(d.details->>'requestedStatus', ''))) NOT IN (
                              'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                              'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                          )
                          AND (
                              lower(btrim(coalesce(d.status, ''))) IN ('active', 'posted', 'активний', 'активна')
                              OR lower(btrim(coalesce(d.details->'raw'->>'status', d.details->>'status', ''))) IN ('active', 'posted', 'активний', 'активна')
                              OR lower(btrim(coalesce(d.details->>'requestedStatus', ''))) IN ('active', 'posted', 'активний', 'активна')
                          )
                          AND (
                              (d.entity_type = 'invoice' AND (
                                  lower(btrim(coalesce(d.kind, ''))) IN ('3', 'out', 'sale', 'salesinvoice', 'outgoinginvoice', 'видаткова накладна', 'видаткованакладна')
                                  OR lower(btrim(coalesce(d.details->'raw'->>'type', d.details->>'type', ''))) IN ('3', 'out', 'sale', 'salesinvoice', 'outgoinginvoice', 'видаткова накладна', 'видаткованакладна')
                                  OR lower(btrim(coalesce(d.details->>'providerTypeCode', ''))) = '3'
                              ))
                              OR (d.entity_type = 'receipt' AND (
                                  lower(btrim(coalesce(d.kind, ''))) IN ('6', 'cash', 'receipt', 'salereceipt', 'salebyreceipt', 'продаж по чеку', 'продажа по чеку', 'продажпочеку', 'продажапочеку')
                                  OR lower(btrim(coalesce(d.details->'raw'->>'type', d.details->>'type', ''))) IN ('6', 'cash', 'receipt', 'salereceipt', 'salebyreceipt', 'продаж по чеку', 'продажа по чеку', 'продажпочеку', 'продажапочеку')
                              ))
                          )
                      )
                  )
                  AND (
                      d.entity_type <> 'receipt'
                      OR NOT EXISTS (
                          SELECT 1
                          FROM accounting.documents i
                          WHERE i.source_account = d.source_account
                            AND lower(i.source_id) = lower(coalesce(
                                nullif(btrim(d.parent_ref), ''),
                                CASE jsonb_typeof(d.details->'parent_document')
                                    WHEN 'string' THEN nullif(btrim(d.details->>'parent_document'), '')
                                    WHEN 'number' THEN d.details->>'parent_document'
                                    WHEN 'object' THEN nullif(coalesce(
                                        nullif(btrim(d.details->'parent_document'->>'external_id'), ''),
                                        btrim(d.details->'parent_document'->>'id')
                                    ), '')
                                END
                            ))
                            AND i.entity_type = 'invoice'
                            AND lower(btrim(coalesce(nullif(i.kind, ''), i.details->>'type', ''))) IN (
                                'out', '3', 'sale', 'salesinvoice', 'outgoinginvoice',
                                'видаткова накладна', 'видаткованакладна'
                            )
                            AND lower(btrim(coalesce(nullif(i.status, ''), i.details->>'status', ''))) IN (
                                'active', 'активна', 'активний', 'posted'
                            )
                            AND lower(btrim(coalesce(i.details->>'status', ''))) NOT IN (
                                'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                                'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                            )
                      )
                  )
                  AND (
                      ({includePos} AND (coalesce(lower(d.details->>'origin'), '') = 'pos' OR d.entity_type = 'receipt'))
                      OR ({includeWholesale} AND coalesce(lower(d.details->>'origin'), '') <> 'pos' AND d.entity_type = 'invoice')
                  )
                ORDER BY d.day DESC, d.id DESC
                LIMIT 1
                """).ToListAsync(ct);

            if (accountingDays.Count > 0 && (latest is null || accountingDays[0] > latest.Value))
            {
                latest = accountingDays[0];
            }
        }

        return latest;
    }

    private static Task<int> CountDraftOutgoingInvoicesAsync(
        DateOnly from,
        DateOnly to,
        PoliValkoDbContext db,
        CancellationToken ct) =>
        db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM accounting.documents d
            WHERE d.day >= {from}
              AND d.day <= {to}
              AND d.entity_type = 'invoice'
              AND lower(btrim(coalesce(d.status, ''))) IN ('draft', 'чернетка')
              AND lower(btrim(coalesce(d.kind, ''))) IN (
                  'out', '3', 'sale', 'salesinvoice', 'outgoinginvoice',
                  'видаткова накладна', 'видаткованакладна'
              )
              AND coalesce(lower(d.details->>'origin'), '') <> 'pos'
            """).SingleAsync(ct);

    private sealed record ExternalCatalogResolution(
        Dictionary<string, AnalyticsCatalogMatch> ByExternalId,
        ILookup<string, AnalyticsCatalogMatch> BySku);

    private static async Task<ExternalCatalogResolution> ResolveExternalCatalogMatchesAsync(
        List<ParsedAccountingDoc> docs,
        ICatalogReporting catalog,
        CancellationToken ct)
    {
        var externalIds = new HashSet<string>(StringComparer.Ordinal);
        var skus = new HashSet<string>(StringComparer.Ordinal);

        foreach (var doc in docs)
        {
            if (IsNativeAccount(doc.SourceAccount)) continue;

            foreach (var line in doc.Lines)
            {
                if (!string.IsNullOrEmpty(line.Code))
                {
                    var prefixed = "dntrade-code:" + line.Code;
                    externalIds.Add(prefixed);
                    externalIds.Add(prefixed.ToLowerInvariant());
                }

                if (!string.IsNullOrEmpty(line.ExternalId))
                {
                    externalIds.Add(line.ExternalId);
                    externalIds.Add(line.ExternalId.ToLowerInvariant());
                }

                if (!string.IsNullOrEmpty(line.Sku))
                {
                    skus.Add(line.Sku);
                    skus.Add(line.Sku.ToUpperInvariant());
                    skus.Add(line.Sku.ToLowerInvariant());
                }
            }
        }

        if (externalIds.Count == 0 && skus.Count == 0)
        {
            return new ExternalCatalogResolution(
                new Dictionary<string, AnalyticsCatalogMatch>(StringComparer.OrdinalIgnoreCase),
                Enumerable.Empty<AnalyticsCatalogMatch>().ToLookup(_ => string.Empty, StringComparer.OrdinalIgnoreCase));
        }

        var matches = await catalog.FindAnalyticsProductsAsync(externalIds, skus, ct);
        var byExternalId = new Dictionary<string, AnalyticsCatalogMatch>(StringComparer.OrdinalIgnoreCase);
        var ambiguousExternalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var match in matches)
        {
            if (string.IsNullOrWhiteSpace(match.ExternalId)) continue;
            if (!byExternalId.TryAdd(match.ExternalId, match) && byExternalId[match.ExternalId].Id != match.Id)
            {
                ambiguousExternalIds.Add(match.ExternalId);
            }
        }

        foreach (var ambiguous in ambiguousExternalIds)
        {
            byExternalId.Remove(ambiguous);
        }

        var bySku = matches
            .Where(m => !string.IsNullOrWhiteSpace(m.Sku))
            .ToLookup(m => m.Sku, StringComparer.OrdinalIgnoreCase);

        return new ExternalCatalogResolution(byExternalId, bySku);
    }

    private static void TrackCustomer(ParsedAccountingDoc doc, HashSet<string> uniqueNamedPartners, ref int walkInSalesCount)
    {
        var trimmedTitle = doc.PartnerTitle.Trim();
        var isWalkInTitle = string.Equals(trimmedTitle, WalkInPartnerName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmedTitle, RetailWalkInPartnerName, StringComparison.OrdinalIgnoreCase);

        if (doc.IsPos && (isWalkInTitle || (doc.PartnerId is null && string.IsNullOrWhiteSpace(doc.PartnerRef))))
        {
            walkInSalesCount++;
            return;
        }

        if (doc.PartnerId is { } pid && pid != Guid.Empty)
        {
            uniqueNamedPartners.Add($"native:{pid:D}");
            return;
        }

        var normalizedRef = NormalizeIdentifier(doc.PartnerRef);
        if (!string.IsNullOrEmpty(normalizedRef) && !isWalkInTitle)
        {
            uniqueNamedPartners.Add($"ref:{doc.SourceAccount.ToLowerInvariant()}:{normalizedRef}");
            return;
        }

        if (!doc.IsPos && !string.IsNullOrEmpty(trimmedTitle) && !isWalkInTitle)
        {
            uniqueNamedPartners.Add($"title:{doc.SourceAccount.ToLowerInvariant()}:{trimmedTitle.ToLowerInvariant()}");
            return;
        }

        walkInSalesCount++;
    }

    private static void AccumulateAccountingLine(
        ParsedAccountingDoc doc,
        ParsedDocLine line,
        bool isReturn,
        ExternalCatalogResolution catalogMatches,
        Dictionary<string, ProductAccumulator> products)
    {
        var sign = isReturn ? -1m : 1m;
        var resolvedCatalogId = line.CatalogProductId;
        var sku = line.Sku;
        var name = line.Name;

        if (resolvedCatalogId == Guid.Empty && !IsNativeAccount(doc.SourceAccount))
        {
            AnalyticsCatalogMatch? match = null;
            if (!string.IsNullOrEmpty(line.Code))
            {
                catalogMatches.ByExternalId.TryGetValue("dntrade-code:" + line.Code, out match);
            }

            if (match is null && !string.IsNullOrEmpty(line.ExternalId))
            {
                catalogMatches.ByExternalId.TryGetValue(line.ExternalId, out match);
            }

            if (match is null && !string.IsNullOrEmpty(line.Sku))
            {
                var skuCandidates = catalogMatches.BySku[line.Sku].ToList();
                if (skuCandidates.Count == 1)
                {
                    match = skuCandidates[0];
                }
            }

            if (match is not null)
            {
                resolvedCatalogId = match.Id;
                if (string.IsNullOrEmpty(sku)) sku = match.Sku;
                if (string.IsNullOrEmpty(name)) name = match.Name;
            }
        }

        string? key;
        if (resolvedCatalogId != Guid.Empty)
        {
            key = CatalogProductKey(resolvedCatalogId);
        }
        else
        {
            var identity = !string.IsNullOrEmpty(line.ExternalId) ? $"id:{line.ExternalId.ToLowerInvariant()}"
                : !string.IsNullOrEmpty(line.Code) ? $"code:{line.Code.ToLowerInvariant()}"
                : !string.IsNullOrEmpty(sku) ? $"sku:{sku.ToLowerInvariant()}"
                : !string.IsNullOrEmpty(name) ? $"name:{name.Trim().ToLowerInvariant()}"
                : null;
            if (identity is null)
            {
                return;
            }

            key = $"ext:{doc.SourceAccount.ToLowerInvariant()}:{identity}";
        }

        var prod = GetOrAdd(products, key);
        if (resolvedCatalogId != Guid.Empty)
        {
            prod.CatalogProductId = resolvedCatalogId;
        }

        if (string.IsNullOrEmpty(prod.Sku)) prod.Sku = sku;
        if (string.IsNullOrEmpty(prod.Name)) prod.Name = name;
        prod.Quantity += sign * line.Quantity;
        prod.Revenue += sign * line.Total;
    }

    internal static ParsedAccountingDoc? ClassifyAndParseAccountingDoc(AccountingDocRow row)
    {
        var isNative = IsNativeAccount(row.SourceAccount);

        string? rawKind = null;
        string? rawStatus = null;
        string? rawCurrency = null;
        string? providerTypeCode = null;
        string? requestedStatus = null;
        string? parentDocType = null;
        string? detailsPartnerRef = null;
        string? detailsPartnerTitle = null;
        decimal? detailsTotal = null;

        decimal cashAmount = 0m;
        decimal cardAmount = 0m;
        decimal bankAmount = 0m;
        string? explicitPaymentMethod = null;
        decimal discountAmount = 0m;
        Guid? posOrderId = null;
        DateTimeOffset? createdAt = null;
        int? localClockHour = null;
        List<ParsedDocLine> lines = [];

        JsonDocument? parsedJson = null;
        JsonElement raw = default;
        var hasRaw = false;

        if (!string.IsNullOrWhiteSpace(row.DetailsJson))
        {
            try
            {
                parsedJson = JsonDocument.Parse(row.DetailsJson);
                var root = parsedJson.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("raw", out var rawEl) && rawEl.ValueKind == JsonValueKind.Object)
                    {
                        providerTypeCode = TryReadText(root, "providerTypeCode");
                        requestedStatus = TryReadText(root, "requestedStatus");
                        raw = rawEl;
                    }
                    else
                    {
                        raw = root;
                    }

                    hasRaw = true;
                    rawKind = TryReadText(raw, "type");
                    rawStatus = TryReadText(raw, "status");
                    rawCurrency = TryReadText(raw, "currency_iso");
                    detailsTotal = TryReadDecimalProperty(raw, "total");

                    if (raw.TryGetProperty("parent_document", out var parentEl) && parentEl.ValueKind == JsonValueKind.Object)
                    {
                        parentDocType = TryReadText(parentEl, "type");
                    }

                    if (raw.TryGetProperty("partner", out var partnerEl) && partnerEl.ValueKind == JsonValueKind.Object)
                    {
                        detailsPartnerRef = TryReadText(partnerEl, "external_id") ?? TryReadText(partnerEl, "id");
                        detailsPartnerTitle = TryReadText(partnerEl, "title") ?? TryReadText(partnerEl, "name");
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed JSON details; header metadata remains usable.
            }
        }

        using (parsedJson)
        {
            if (!IsStatusAllowed(isNative, row.Status, rawStatus, requestedStatus))
            {
                return null;
            }

            if (!IsCurrencyHryvnia(row.Currency, rawCurrency))
            {
                return null;
            }

            var category = ClassifyDocumentCategory(isNative, row.EntityType, row.Kind, rawKind, providerTypeCode, row.HasParentInvoice);
            if (category == AccountingDocCategory.None)
            {
                return null;
            }

            var resolvedTotal = row.Total ?? detailsTotal;
            if (resolvedTotal is null || decimal.Abs(resolvedTotal.Value) > MaxReasonableAmount)
            {
                return null;
            }

            var total = decimal.Abs(resolvedTotal.Value);
            var isReturn = category == AccountingDocCategory.Return;
            var isOriginPos = string.Equals(row.Origin, "pos", StringComparison.OrdinalIgnoreCase);
            var isPos = isOriginPos
                || category == AccountingDocCategory.Receipt
                || (isReturn && (row.HasParentReceipt || IsReceiptKindToken(row.ParentKind) || IsReceiptKindToken(parentDocType)));

            if (hasRaw)
            {
                if (raw.TryGetProperty("pos", out var posEl) && posEl.ValueKind == JsonValueKind.Object)
                {
                    if (posEl.TryGetProperty("cashAmount", out var ca) && TryReadDecimal(ca, out var cashVal))
                        cashAmount = Math.Max(0m, cashVal);
                    if (posEl.TryGetProperty("cardAmount", out var cd) && TryReadDecimal(cd, out var cardVal))
                        cardAmount = Math.Max(0m, cardVal);
                    if (posEl.TryGetProperty("discountAmount", out var da) && TryReadDecimal(da, out var discVal))
                        discountAmount = Math.Max(0m, discVal);
                    if (posEl.TryGetProperty("orderId", out var oid)
                        && oid.ValueKind == JsonValueKind.String
                        && Guid.TryParse(oid.GetString(), out var parsedOrderId)
                        && parsedOrderId != Guid.Empty)
                    {
                        posOrderId = parsedOrderId;
                    }

                    if (posEl.TryGetProperty("createdAt", out var cat)
                        && cat.ValueKind == JsonValueKind.String
                        && TryParseInstantTimestamp(cat.GetString(), out var parsedCreatedAt))
                    {
                        createdAt = parsedCreatedAt;
                    }
                }

                if (cashAmount == 0m && cardAmount == 0m && bankAmount == 0m)
                {
                    ExtractDocumentPayments(raw, isPos, out cashAmount, out cardAmount, out bankAmount, out explicitPaymentMethod);
                }
            }

            if (isReturn && isPos
                && cashAmount == 0m && cardAmount == 0m && bankAmount == 0m
                && explicitPaymentMethod is null
                && !string.IsNullOrWhiteSpace(row.ParentDetailsJson))
            {
                explicitPaymentMethod = ResolveParentReceiptPaymentMethod(row.ParentDetailsJson);
            }

            if (hasRaw)
            {

                if (createdAt is null)
                {
                    var rootCreatedAt = TryReadText(raw, "createdAt") ?? TryReadText(raw, "created_at");
                    if (!string.IsNullOrEmpty(rootCreatedAt))
                    {
                        ParseDocumentDateStamp(rootCreatedAt, isNative, out createdAt, out localClockHour);
                    }
                }

                if (createdAt is null && localClockHour is null)
                {
                    var dateStamp = TryReadText(raw, "date")
                        ?? TryReadText(raw, "document_date")
                        ?? TryReadText(raw, "created_at")
                        ?? TryReadText(raw, "createdAt");
                    if (!string.IsNullOrEmpty(dateStamp))
                    {
                        ParseDocumentDateStamp(dateStamp, isNative, out createdAt, out localClockHour);
                    }
                }

                if (TryGetLinesArray(raw, out var linesEl))
                {
                    foreach (var item in linesEl.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        var parsedLine = ParseDocumentLine(item, isNative, isReturn);
                        if (parsedLine is not null)
                        {
                            lines.Add(parsedLine);
                        }
                    }
                }
            }

            var partnerRef = !string.IsNullOrWhiteSpace(row.PartnerRef) ? row.PartnerRef : (detailsPartnerRef ?? string.Empty);
            var partnerTitle = !string.IsNullOrWhiteSpace(row.PartnerTitle) ? row.PartnerTitle : (detailsPartnerTitle ?? string.Empty);

            return new ParsedAccountingDoc(
                row.Id,
                row.SourceAccount,
                category,
                isReturn,
                isPos,
                row.Day,
                total,
                row.PartnerId,
                partnerRef,
                partnerTitle,
                cashAmount,
                cardAmount,
                bankAmount,
                explicitPaymentMethod,
                discountAmount,
                posOrderId,
                createdAt,
                localClockHour,
                lines);
        }
    }

    private static bool IsStatusAllowed(bool isNative, string? headerStatus, string? bodyStatus, string? requestedStatus)
    {
        var header = NormalizeStatus(headerStatus);
        if (isNative)
        {
            return header == "posted";
        }

        var body = NormalizeStatus(bodyStatus);
        var requested = NormalizeStatus(requestedStatus);

        if (InactiveStatuses.Contains(header) || InactiveStatuses.Contains(body) || InactiveStatuses.Contains(requested))
        {
            return false;
        }

        return ActiveStatuses.Contains(header) || ActiveStatuses.Contains(body) || ActiveStatuses.Contains(requested);
    }

    private static bool IsCurrencyHryvnia(string? headerCurrency, string? bodyCurrency)
    {
        var header = NormalizeIdentifier(headerCurrency);
        var body = NormalizeIdentifier(bodyCurrency);

        if (!string.IsNullOrEmpty(header) && header is not ("uah" or "980"))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(body) && body is not ("uah" or "980"))
        {
            return false;
        }

        return true;
    }

    private static AccountingDocCategory ClassifyDocumentCategory(
        bool isNative,
        string entityType,
        string? headerKind,
        string? rawKind,
        string? providerTypeCode,
        bool hasParentInvoice)
    {
        if (isNative)
        {
            if (string.Equals(entityType, "invoice", StringComparison.OrdinalIgnoreCase))
            {
                return string.Equals(headerKind?.Trim(), "out", StringComparison.OrdinalIgnoreCase)
                    ? AccountingDocCategory.Sale
                    : AccountingDocCategory.None;
            }

            if (string.Equals(entityType, "customerReturn", StringComparison.OrdinalIgnoreCase))
            {
                return AccountingDocCategory.Return;
            }

            if (string.Equals(entityType, "receipt", StringComparison.OrdinalIgnoreCase))
            {
                var kindNorm = NormalizeKind(headerKind);
                return !hasParentInvoice
                    && (string.IsNullOrEmpty(kindNorm) || kindNorm is "out" or "sale" || ReceiptKinds.Contains(kindNorm))
                    ? AccountingDocCategory.Receipt
                    : AccountingDocCategory.None;
            }

            return AccountingDocCategory.None;
        }

        if (string.Equals(entityType, "receipt", StringComparison.OrdinalIgnoreCase))
        {
            if (hasParentInvoice)
            {
                return AccountingDocCategory.None;
            }

            var kindNorm = NormalizeKind(headerKind);
            var rawNorm = NormalizeKind(rawKind);
            if (OtherDocumentKinds.Contains(kindNorm) || OtherDocumentKinds.Contains(rawNorm)
                || ReturnKinds.Contains(kindNorm) || ReturnKinds.Contains(rawNorm))
            {
                return AccountingDocCategory.None;
            }

            return ReceiptKinds.Contains(kindNorm) || ReceiptKinds.Contains(rawNorm)
                ? AccountingDocCategory.Receipt
                : AccountingDocCategory.None;
        }

        if (string.Equals(entityType, "customerReturn", StringComparison.OrdinalIgnoreCase))
        {
            var codeNorm = NormalizeKind(providerTypeCode);
            var kindNorm = NormalizeKind(headerKind);
            var rawNorm = NormalizeKind(rawKind);
            if (OtherDocumentKinds.Contains(codeNorm) || OtherDocumentKinds.Contains(kindNorm) || OtherDocumentKinds.Contains(rawNorm))
            {
                return AccountingDocCategory.None;
            }

            return AccountingDocCategory.Return;
        }

        if (string.Equals(entityType, "invoice", StringComparison.OrdinalIgnoreCase))
        {
            var codeNorm = NormalizeKind(providerTypeCode);
            if (!string.IsNullOrEmpty(codeNorm) && codeNorm.All(char.IsAsciiDigit) && codeNorm is not ("3" or "7"))
            {
                return AccountingDocCategory.None;
            }

            var kindNorm = NormalizeKind(headerKind);
            var rawNorm = NormalizeKind(rawKind);
            if (OtherDocumentKinds.Contains(codeNorm) || OtherDocumentKinds.Contains(kindNorm) || OtherDocumentKinds.Contains(rawNorm))
            {
                return AccountingDocCategory.None;
            }

            var matched = new List<AccountingDocCategory>(3);
            foreach (var token in new[] { codeNorm, kindNorm, rawNorm })
            {
                if (string.IsNullOrEmpty(token)) continue;
                if (SaleKinds.Contains(token)) matched.Add(AccountingDocCategory.Sale);
                else if (ReturnKinds.Contains(token)) matched.Add(AccountingDocCategory.Return);
                else if (ReceiptKinds.Contains(token)) matched.Add(AccountingDocCategory.Receipt);
            }

            if (matched.Count == 0)
            {
                return AccountingDocCategory.None;
            }

            var hasReturn = matched.Contains(AccountingDocCategory.Return);
            if (hasReturn && matched.Distinct().Count() > 1)
            {
                return AccountingDocCategory.None;
            }

            // Receipts are counted only from entity_type='receipt' (matching business-analytics dashboard.py).
            if (matched[0] == AccountingDocCategory.Receipt)
            {
                return AccountingDocCategory.None;
            }

            return matched[0];
        }

        return AccountingDocCategory.None;
    }

    private static void ExtractDocumentPayments(
        JsonElement raw,
        bool isPos,
        out decimal cashAmount,
        out decimal cardAmount,
        out decimal bankAmount,
        out string? explicitMethod)
    {
        cashAmount = 0m;
        cardAmount = 0m;
        bankAmount = 0m;
        explicitMethod = null;

        cashAmount = FirstPositiveDecimal(raw, "cashAmount", "cash_amount", "cash_sum", "cashSum", "sum_cash", "cash");
        cardAmount = FirstPositiveDecimal(raw, "cardAmount", "card_amount", "card_sum", "cardSum", "sum_card",
            "non_cash_sum", "non_cash", "cashless_sum", "cashless", "terminal_sum", "card", "terminal");
        bankAmount = FirstPositiveDecimal(raw, "bankAmount", "bank_amount", "bank_sum", "bankSum", "iban_sum");

        if (cashAmount > 0m || cardAmount > 0m || bankAmount > 0m)
        {
            return;
        }

        if (raw.TryGetProperty("payments", out var paymentsEl) && paymentsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in paymentsEl.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var amount = FirstPositiveDecimal(entry, "amount", "sum", "value", "total");
                if (amount <= 0m) continue;

                var typeText = ExtractPaymentTypeText(entry);
                var mapped = MapExternalPaymentType(typeText, isPos);
                if (mapped == "cash") cashAmount += amount;
                else if (mapped == "card_pos") cardAmount += amount;
                else if (mapped == "bank_transfer") bankAmount += amount;
            }

            if (cashAmount > 0m || cardAmount > 0m || bankAmount > 0m)
            {
                return;
            }
        }

        var singleType = ExtractPaymentTypeText(raw);
        if (!string.IsNullOrEmpty(singleType))
        {
            explicitMethod = MapExternalPaymentType(singleType, isPos);
        }
    }

    private static string? ResolveParentReceiptPaymentMethod(string parentDetailsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(parentDetailsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var raw = root.TryGetProperty("raw", out var rawEl) && rawEl.ValueKind == JsonValueKind.Object ? rawEl : root;

            ExtractDocumentPayments(raw, isPos: true, out var cash, out var card, out var bank, out var explicitMethod);
            if (cash > 0m && card == 0m && bank == 0m) return "cash";
            if (card > 0m && cash == 0m && bank == 0m) return "card_pos";
            if (bank > 0m && cash == 0m && card == 0m) return "bank_transfer";
            if (cash == 0m && card == 0m && bank == 0m) return explicitMethod;
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ExtractPaymentTypeText(JsonElement obj)
    {
        foreach (var prop in new[] { "payment_type", "paymentType", "payment_method", "paymentMethod", "pay_type", "payType", "method", "type" })
        {
            if (prop == "type" && !obj.TryGetProperty("amount", out _) && !obj.TryGetProperty("sum", out _))
            {
                continue;
            }

            if (!obj.TryGetProperty(prop, out var el)) continue;
            if (el.ValueKind == JsonValueKind.String)
            {
                var text = el.GetString()?.Trim();
                if (!string.IsNullOrEmpty(text)) return text;
            }
            else if (el.ValueKind == JsonValueKind.Object)
            {
                var nested = TryReadText(el, "code") ?? TryReadText(el, "type") ?? TryReadText(el, "title") ?? TryReadText(el, "name");
                if (!string.IsNullOrEmpty(nested)) return nested;
            }
        }

        return null;
    }

    internal static string? MapExternalPaymentType(string? rawType, bool isPos)
    {
        if (string.IsNullOrWhiteSpace(rawType)) return null;
        var norm = rawType.Trim().ToLowerInvariant();
        var compact = NormalizeKind(norm);

        // Check cashless ("безготівк...") before cash ("готівк...") since the Ukrainian word contains the root.
        if (compact is "cashless" or "noncash" or "безготівка" or "безготівковий"
            || norm.Contains("безготівк", StringComparison.Ordinal))
        {
            return isPos ? "card_pos" : "bank_transfer";
        }

        if (compact is "cash" or "cashpayment" or "нал" or "наличные" or "готівка" or "готівкою" or "готівковий"
            || norm.Contains("готівк", StringComparison.Ordinal))
        {
            return "cash";
        }

        if (compact is "card" or "cardpos" or "pos" or "terminal" or "acquiring" or "карта" or "картка" or "карткою" or "термінал"
            || norm.Contains("карт", StringComparison.Ordinal)
            || norm.Contains("термінал", StringComparison.Ordinal)
            || norm.Contains("еквайр", StringComparison.Ordinal))
        {
            return "card_pos";
        }

        if (compact is "bank" or "banktransfer" or "iban" or "wire" or "рахунок" or "переказ" or "безнал"
            || norm.Contains("iban", StringComparison.Ordinal)
            || norm.Contains("рахунок", StringComparison.Ordinal)
            || norm.Contains("переказ", StringComparison.Ordinal)
            || norm.Contains("р/р", StringComparison.Ordinal))
        {
            return "bank_transfer";
        }

        return null;
    }

    private static bool TryGetLinesArray(JsonElement raw, out JsonElement linesEl)
    {
        if (raw.TryGetProperty("products", out linesEl) && linesEl.ValueKind == JsonValueKind.Array)
        {
            return true;
        }

        if (raw.TryGetProperty("items", out linesEl) && linesEl.ValueKind == JsonValueKind.Array)
        {
            return true;
        }

        linesEl = default;
        return false;
    }

    private static ParsedDocLine? ParseDocumentLine(JsonElement item, bool isNative, bool isReturn)
    {
        var catalogProductId = Guid.Empty;
        var externalId = string.Empty;
        var code = string.Empty;
        var sku = string.Empty;
        var name = string.Empty;

        if (item.TryGetProperty("product", out var prodEl) && prodEl.ValueKind == JsonValueKind.Object)
        {
            var rawId = TryReadText(prodEl, "id") ?? TryReadText(prodEl, "external_id");
            if (!string.IsNullOrEmpty(rawId))
            {
                if (isNative && Guid.TryParse(rawId, out var parsedPid) && parsedPid != Guid.Empty)
                {
                    catalogProductId = parsedPid;
                }
                else if (NormalizeIdentifier(rawId).Length > 0)
                {
                    externalId = rawId;
                }
            }

            code = TryReadText(prodEl, "code") ?? string.Empty;
            sku = TryReadText(prodEl, "sku") ?? string.Empty;
            name = TryReadText(prodEl, "title") ?? TryReadText(prodEl, "name") ?? string.Empty;
        }
        else
        {
            var rawId = TryReadText(item, "product_id") ?? TryReadText(item, "productId");
            if (!string.IsNullOrEmpty(rawId))
            {
                if (isNative && Guid.TryParse(rawId, out var parsedPid) && parsedPid != Guid.Empty)
                {
                    catalogProductId = parsedPid;
                }
                else if (NormalizeIdentifier(rawId).Length > 0)
                {
                    externalId = rawId;
                }
            }

            code = TryReadText(item, "code") ?? string.Empty;
            sku = TryReadText(item, "sku") ?? string.Empty;
            name = TryReadText(item, "title") ?? TryReadText(item, "name") ?? string.Empty;
        }

        decimal parsedQty = 0m;
        var hasQty = (item.TryGetProperty("quantity", out var qtyEl) && TryReadDecimal(qtyEl, out parsedQty))
            || (item.TryGetProperty("qty", out var qtyAltEl) && TryReadDecimal(qtyAltEl, out parsedQty));
        if (!hasQty)
        {
            parsedQty = 0m;
        }

        decimal parsedTotal = 0m;
        var hasTotal = (item.TryGetProperty("total", out var totalEl) && TryReadDecimal(totalEl, out parsedTotal))
            || (item.TryGetProperty("amount", out var amountEl) && TryReadDecimal(amountEl, out parsedTotal));
        if (!hasTotal)
        {
            if (item.TryGetProperty("price", out var priceEl) && TryReadDecimal(priceEl, out var parsedPrice))
            {
                parsedTotal = decimal.Round(parsedQty * parsedPrice, 2, MidpointRounding.AwayFromZero);
            }
            else
            {
                parsedTotal = 0m;
            }
        }

        if (decimal.Abs(parsedQty) > MaxReasonableAmount || decimal.Abs(parsedTotal) > MaxReasonableAmount)
        {
            return null;
        }

        if (isReturn)
        {
            parsedQty = decimal.Abs(parsedQty);
            parsedTotal = decimal.Abs(parsedTotal);
        }
        else if (parsedQty < 0m || parsedTotal < 0m)
        {
            return null;
        }

        if (string.IsNullOrEmpty(name))
        {
            name = !string.IsNullOrEmpty(sku) ? sku : !string.IsNullOrEmpty(code) ? code : externalId;
        }

        return new ParsedDocLine(catalogProductId, externalId, code, sku, name, parsedQty, parsedTotal);
    }

    internal static void AllocateDocumentPayments(
        ParsedAccountingDoc doc,
        bool isReturn,
        Dictionary<Guid, (decimal Cash, decimal Bank, decimal Card)> wholesalePayments,
        Dictionary<string, PaymentAccumulator> paymentMethods)
    {
        var sign = isReturn ? -1m : 1m;
        if (doc.IsPos)
        {
            if (doc.CashAmount > 0m || doc.CardAmount > 0m || doc.BankAmount > 0m)
            {
                // DNTrade stores cash tendered BEFORE customer change; allocate non-cash tenders first,
                // then cap cash to the remaining receipt total so change never produces negative "other".
                var remaining = doc.Total;
                var allocatedCard = Math.Min(doc.CardAmount, Math.Max(0m, remaining));
                remaining -= allocatedCard;
                var allocatedBank = Math.Min(doc.BankAmount, Math.Max(0m, remaining));
                remaining -= allocatedBank;
                var allocatedCash = Math.Min(doc.CashAmount, Math.Max(0m, remaining));
                remaining -= allocatedCash;

                if (allocatedCard > 0m)
                {
                    var acc = GetOrAdd(paymentMethods, "card_pos");
                    acc.Amount += sign * allocatedCard;
                    if (!isReturn) acc.Orders++;
                }

                if (allocatedBank > 0m)
                {
                    var acc = GetOrAdd(paymentMethods, "bank_transfer");
                    acc.Amount += sign * allocatedBank;
                    if (!isReturn) acc.Orders++;
                }

                if (allocatedCash > 0m)
                {
                    var acc = GetOrAdd(paymentMethods, "cash");
                    acc.Amount += sign * allocatedCash;
                    if (!isReturn) acc.Orders++;
                }

                if (remaining > 0m)
                {
                    var acc = GetOrAdd(paymentMethods, "other");
                    acc.Amount += sign * remaining;
                }

                return;
            }

            var targetMethod = doc.ExplicitPaymentMethod ?? "other";
            if (doc.Total != 0m || !isReturn)
            {
                var acc = GetOrAdd(paymentMethods, targetMethod);
                acc.Amount += sign * doc.Total;
                if (!isReturn) acc.Orders++;
            }

            return;
        }

        var (paidCashRaw, paidBankRaw, paidCardRaw) = wholesalePayments.GetValueOrDefault(doc.Id);
        if (paidCashRaw > 0m || paidBankRaw > 0m || paidCardRaw > 0m)
        {
            var remaining = doc.Total;
            var allocatedCash = Math.Min(Math.Max(0m, paidCashRaw), Math.Max(0m, remaining));
            remaining -= allocatedCash;
            var allocatedBank = Math.Min(Math.Max(0m, paidBankRaw), Math.Max(0m, remaining));
            remaining -= allocatedBank;
            var allocatedCard = Math.Min(Math.Max(0m, paidCardRaw), Math.Max(0m, remaining));
            remaining -= allocatedCard;

            if (allocatedCash > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "cash");
                acc.Amount += sign * allocatedCash;
                if (!isReturn) acc.Orders++;
            }

            if (allocatedBank > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "bank_transfer");
                acc.Amount += sign * allocatedBank;
                if (!isReturn) acc.Orders++;
            }

            if (allocatedCard > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "card_pos");
                acc.Amount += sign * allocatedCard;
                if (!isReturn) acc.Orders++;
            }

            if (remaining != 0m)
            {
                var acc = GetOrAdd(paymentMethods, "other");
                acc.Amount += sign * remaining;
            }

            return;
        }

        if (doc.CashAmount > 0m || doc.CardAmount > 0m || doc.BankAmount > 0m)
        {
            var remaining = doc.Total;
            var allocatedCash = Math.Min(doc.CashAmount, Math.Max(0m, remaining));
            remaining -= allocatedCash;
            var allocatedBank = Math.Min(doc.BankAmount, Math.Max(0m, remaining));
            remaining -= allocatedBank;
            var allocatedCard = Math.Min(doc.CardAmount, Math.Max(0m, remaining));
            remaining -= allocatedCard;

            if (allocatedCash > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "cash");
                acc.Amount += sign * allocatedCash;
                if (!isReturn) acc.Orders++;
            }

            if (allocatedBank > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "bank_transfer");
                acc.Amount += sign * allocatedBank;
                if (!isReturn) acc.Orders++;
            }

            if (allocatedCard > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "card_pos");
                acc.Amount += sign * allocatedCard;
                if (!isReturn) acc.Orders++;
            }

            if (remaining != 0m)
            {
                var acc = GetOrAdd(paymentMethods, "other");
                acc.Amount += sign * remaining;
            }

            return;
        }

        var wholesaleMethod = doc.ExplicitPaymentMethod ?? "other";
        if (doc.Total != 0m || !isReturn)
        {
            var acc = GetOrAdd(paymentMethods, wholesaleMethod);
            acc.Amount += sign * doc.Total;
            if (!isReturn) acc.Orders++;
        }
    }

    internal static int ResolveDocumentHour(ParsedAccountingDoc doc)
    {
        if (doc.CreatedAt is { } createdAt)
        {
            return KyivTime.ToLocal(createdAt).Hour;
        }

        if (doc.LocalClockHour is >= 0 and <= 23)
        {
            return doc.LocalClockHour.Value;
        }

        if (TryExtractUuidV7Timestamp(doc.Id, out var uuidTimestamp))
        {
            var local = KyivTime.ToLocal(uuidTimestamp);
            if (DateOnly.FromDateTime(local.DateTime) == doc.Day)
            {
                return local.Hour;
            }
        }

        return 0;
    }

    private static bool TryParseInstantTimestamp(string? raw, out DateTimeOffset timestamp)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            timestamp = default;
            return false;
        }

        var trimmed = raw.Trim();
        if (!HasExplicitTimeZone(trimmed))
        {
            timestamp = default;
            return false;
        }

        return DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out timestamp);
    }

    private static void ParseDocumentDateStamp(string raw, bool isNative, out DateTimeOffset? instant, out int? localClockHour)
    {
        instant = null;
        localClockHour = null;

        var trimmed = raw.Trim();
        if (!trimmed.Contains(':', StringComparison.Ordinal))
        {
            return;
        }

        // DNTrade writes shop local Kyiv clock time with a trailing Z / +00:00 (see business-analytics source.py).
        // Parse wall-clock hour directly for naive timestamps and non-native UTC-marked stamps; convert explicit non-UTC offsets.
        if (HasExplicitTimeZone(trimmed))
        {
            if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            {
                if (!isNative && dto.Offset == TimeSpan.Zero)
                {
                    localClockHour = dto.Hour;
                }
                else
                {
                    instant = dto;
                }
            }

            return;
        }

        if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localDt)
            || DateTime.TryParseExact(
                trimmed,
                ["dd.MM.yyyy HH:mm:ss", "dd.MM.yyyy HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out localDt))
        {
            localClockHour = localDt.Hour;
        }
    }

    private static bool HasExplicitTimeZone(string text)
    {
        if (text.EndsWith('Z') || text.EndsWith('z'))
        {
            return true;
        }

        var tIndex = text.IndexOfAny(['T', ' ']);
        if (tIndex < 0) return false;
        var timePart = text[(tIndex + 1)..];
        return timePart.Contains('+', StringComparison.Ordinal) || timePart.Contains('-', StringComparison.Ordinal);
    }

    private static decimal FirstPositiveDecimal(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var el) && TryReadDecimal(el, out var val) && val > 0m && val <= MaxReasonableAmount)
            {
                return val;
            }
        }

        return 0m;
    }

    private static decimal? TryReadDecimalProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && TryReadDecimal(el, out var val) ? val : null;

    private static string? TryReadText(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString()?.Trim(),
            JsonValueKind.Number => el.GetRawText(),
            _ => null,
        };
    }

    private static bool IsNativeAccount(string? sourceAccount) =>
        string.Equals(sourceAccount, NativeAccount, StringComparison.OrdinalIgnoreCase);

    private static string CatalogProductKey(Guid productId) => $"catalog:{productId:D}";

    private static string NormalizeStatus(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    private static string NormalizeKind(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var trimmed = value.Trim();
        return trimmed.Any(char.IsLetter)
            ? string.Concat(trimmed.Where(char.IsLetterOrDigit)).ToLowerInvariant()
            : trimmed.ToLowerInvariant();
    }

    private static string NormalizeIdentifier(string? value)
    {
        var text = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return text is "0" or "00000000-0000-0000-0000-000000000000" ? string.Empty : text;
    }

    private static bool IsReceiptKindToken(string? value) =>
        ReceiptKinds.Contains(NormalizeKind(value));

    private static bool TryExtractUuidV7Timestamp(Guid id, out DateTimeOffset timestamp)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes, bigEndian: true, out _);
        if ((bytes[6] & 0xF0) == 0x70)
        {
            long unixMs = ((long)bytes[0] << 40)
                | ((long)bytes[1] << 32)
                | ((long)bytes[2] << 24)
                | ((long)bytes[3] << 16)
                | ((long)bytes[4] << 8)
                | bytes[5];
            if (unixMs > 0 && unixMs < 4_102_444_800_000L) // before year 2100
            {
                timestamp = DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
                return true;
            }
        }

        timestamp = default;
        return false;
    }

    private static bool TryReadDecimal(JsonElement element, out decimal value)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out value))
        {
            return true;
        }

        if (element.ValueKind == JsonValueKind.String
            && decimal.TryParse(element.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        value = 0m;
        return false;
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
