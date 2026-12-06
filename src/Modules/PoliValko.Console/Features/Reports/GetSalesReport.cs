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

    private sealed record AccountingDocRow(
        Guid Id,
        string EntityType,
        string Kind,
        DateOnly Day,
        decimal Total,
        Guid? PartnerId,
        string PartnerTitle,
        string Origin,
        string DetailsJson);

    private sealed record WholesalePaymentRow(
        Guid DocumentId,
        string Method,
        decimal Amount);

    private sealed record ParsedDocLine(
        Guid ProductId,
        string Sku,
        string Name,
        decimal Quantity,
        decimal Total);

    private sealed record ParsedAccountingDoc(
        Guid Id,
        bool IsReturn,
        bool IsPos,
        DateOnly Day,
        decimal Total,
        Guid? PartnerId,
        string PartnerTitle,
        decimal CashAmount,
        decimal CardAmount,
        decimal DiscountAmount,
        Guid? PosOrderId,
        DateTimeOffset? CreatedAt,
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

    private sealed class PaymentAccumulator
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
        public decimal Discounts;
        public int PosLinkedPickupOrders;
        public decimal PosLinkedPickupRevenue;
        public Dictionary<DateOnly, DayAccumulator> Days { get; } = [];
        public HourAccumulator[] Hours { get; } = Enumerable.Range(0, 24).Select(_ => new HourAccumulator()).ToArray();
        public Dictionary<string, ChannelAccumulator> Channels { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, PaymentAccumulator> PaymentMethods { get; } = new(StringComparer.Ordinal);
        public Dictionary<OrderStatus, StatusAccumulator> OrderStatuses { get; } = [];
        public Dictionary<Guid, ProductAccumulator> Products { get; } = [];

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

        var current = await LoadWindowAsync(query.From, query.To, query.Channel, includesAccounting, db, ordering, ct);
        WindowMetrics? previous = query.CompareFrom.HasValue && query.CompareTo.HasValue
            ? await LoadWindowAsync(query.CompareFrom.Value, query.CompareTo.Value, query.Channel, includesAccounting, db, ordering, ct)
            : null;

        var byDay = BuildByDay(query, current, previous);
        var byHour = query.Days == 1 ? BuildByHour(current, previous) : [];
        var byChannel = BuildByChannel(query, includesAccounting, current, previous);
        var byPaymentMethod = BuildByPaymentMethod(current, previous);
        var byOrderStatus = BuildByOrderStatus(query, current, previous);
        var topProducts = await BuildTopProductsAsync(current, previous, catalog, ct);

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
            topProducts));
    }

    private static async Task<WindowMetrics> LoadWindowAsync(
        DateOnly from,
        DateOnly to,
        string channel,
        bool includesAccounting,
        PoliValkoDbContext db,
        IOrderReporting ordering,
        CancellationToken ct)
    {
        var metrics = new WindowMetrics();
        var isSingleDay = from == to;

        var includeOnline = channel is ReportChannels.All or ReportChannels.Online;
        var includePos = includesAccounting && channel is ReportChannels.All or ReportChannels.Pos;
        var includeWholesale = includesAccounting && channel is ReportChannels.All or ReportChannels.Wholesale;

        var uniqueOnlinePhones = new HashSet<string>(StringComparer.Ordinal);
        var uniqueNamedPartners = new HashSet<Guid>();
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
                    metrics.PosLinkedPickupOrders++;
                    metrics.PosLinkedPickupRevenue += excluded.Total;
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

                var counted = IsRecognized(order.Status);
                var countsForGross = counted || order.CountRevenueWhenCancelled;

                if (counted)
                {
                    metrics.Orders++;
                    onlineChannel.Orders++;
                    if (!string.IsNullOrWhiteSpace(order.CustomerPhone))
                    {
                        uniqueOnlinePhones.Add(order.CustomerPhone);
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

                var prod = GetOrAdd(metrics.Products, item.ProductId);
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

                    var prod = GetOrAdd(metrics.Products, line.ProductId);
                    if (string.IsNullOrEmpty(prod.Sku)) prod.Sku = line.Sku;
                    if (string.IsNullOrEmpty(prod.Name)) prod.Name = line.Name;
                    prod.Quantity -= line.Quantity;
                    prod.Revenue -= line.Amount;
                }
            }
        }

        if (includePos || includeWholesale)
        {
            var rawDocs = await db.Database.SqlQuery<AccountingDocRow>($"""
                SELECT d.id,
                       d.entity_type,
                       coalesce(d.kind, '') AS kind,
                       d.day,
                       coalesce(d.total, 0) AS total,
                       d.native_partner_id AS partner_id,
                       coalesce(d.partner_title, '') AS partner_title,
                       coalesce(d.details->>'origin', '') AS origin,
                       d.details::text AS details_json
                FROM accounting.documents d
                WHERE d.source_account = 'polivalko-native'
                  AND d.status = 'posted'
                  AND d.day >= {from}
                  AND d.day <= {to}
                  AND (
                      (d.entity_type = 'invoice' AND d.kind = 'out')
                      OR (d.entity_type = 'customerReturn' AND d.kind = 'customerReturn')
                  )
                """).ToListAsync(ct);

            var parsedDocs = rawDocs
                .Select(ParseAccountingDoc)
                .Where(d => (d.IsPos && includePos) || (!d.IsPos && includeWholesale))
                .ToList();

            var wholesaleDocIds = parsedDocs.Where(d => !d.IsPos).Select(d => d.Id).ToArray();
            var wholesalePayments = new Dictionary<Guid, (decimal Cash, decimal Bank)>();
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

                    wholesalePayments[row.DocumentId] = currentPair;
                }
            }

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

                    if (doc.IsPos && string.Equals(doc.PartnerTitle.Trim(), WalkInPartnerName, StringComparison.OrdinalIgnoreCase))
                    {
                        walkInSalesCount++;
                    }
                    else if (doc.PartnerId is { } pid && pid != Guid.Empty)
                    {
                        uniqueNamedPartners.Add(pid);
                    }
                    else
                    {
                        walkInSalesCount++;
                    }

                    AllocateDocumentPayments(doc, isReturn: false, wholesalePayments, metrics.PaymentMethods);

                    foreach (var line in doc.Lines)
                    {
                        metrics.ItemsSold += line.Quantity;
                        dayAcc.ItemsSold += line.Quantity;

                        if (line.ProductId != Guid.Empty)
                        {
                            var prod = GetOrAdd(metrics.Products, line.ProductId);
                            if (string.IsNullOrEmpty(prod.Sku)) prod.Sku = line.Sku;
                            if (string.IsNullOrEmpty(prod.Name)) prod.Name = line.Name;
                            prod.Quantity += line.Quantity;
                            prod.Revenue += line.Total;
                        }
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

                        if (line.ProductId != Guid.Empty)
                        {
                            var prod = GetOrAdd(metrics.Products, line.ProductId);
                            if (string.IsNullOrEmpty(prod.Sku)) prod.Sku = line.Sku;
                            if (string.IsNullOrEmpty(prod.Name)) prod.Name = line.Name;
                            prod.Quantity -= line.Quantity;
                            prod.Revenue -= line.Total;
                        }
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
            .ThenBy(kv => kv.Key)
            .Take(10)
            .ToList();

        if (top.Count == 0)
        {
            return [];
        }

        var ids = top.Select(kv => kv.Key).ToList();
        var cards = (await catalog.GetProductCardsAsync(ids, ct)).ToDictionary(c => c.Id);

        return top
            .Select(kv =>
            {
                var id = kv.Key;
                var cur = kv.Value;
                var card = cards.GetValueOrDefault(id);
                var sku = !string.IsNullOrWhiteSpace(card?.Sku) ? card.Sku : cur.Sku;
                var name = !string.IsNullOrWhiteSpace(card?.Name) ? card.Name : cur.Name;
                var prev = previous?.Products.GetValueOrDefault(id);

                return new SalesReportTopProductDto(
                    id,
                    sku,
                    name,
                    RoundQty(cur.Quantity),
                    MoneyDto.Hryvnia(cur.Revenue),
                    previous is null ? null : RoundQty(prev?.Quantity ?? 0m),
                    previous is null ? null : MoneyDto.Hryvnia(prev?.Revenue ?? 0m));
            })
            .ToList();
    }

    private static ParsedAccountingDoc ParseAccountingDoc(AccountingDocRow row)
    {
        var isReturn = string.Equals(row.EntityType, "customerReturn", StringComparison.OrdinalIgnoreCase)
            || string.Equals(row.Kind, "customerReturn", StringComparison.OrdinalIgnoreCase);
        var isPos = string.Equals(row.Origin, "pos", StringComparison.OrdinalIgnoreCase);

        decimal cashAmount = 0m;
        decimal cardAmount = 0m;
        decimal discountAmount = 0m;
        Guid? posOrderId = null;
        DateTimeOffset? createdAt = null;
        List<ParsedDocLine> lines = [];

        if (!string.IsNullOrWhiteSpace(row.DetailsJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(row.DetailsJson);
                var root = doc.RootElement;

                if (root.TryGetProperty("pos", out var posEl) && posEl.ValueKind == JsonValueKind.Object)
                {
                    if (posEl.TryGetProperty("cashAmount", out var ca) && TryReadDecimal(ca, out var cashVal))
                        cashAmount = cashVal;
                    if (posEl.TryGetProperty("cardAmount", out var cd) && TryReadDecimal(cd, out var cardVal))
                        cardAmount = cardVal;
                    if (posEl.TryGetProperty("discountAmount", out var da) && TryReadDecimal(da, out var discVal))
                        discountAmount = discVal;
                    if (posEl.TryGetProperty("orderId", out var oid)
                        && oid.ValueKind == JsonValueKind.String
                        && Guid.TryParse(oid.GetString(), out var parsedOrderId)
                        && parsedOrderId != Guid.Empty)
                    {
                        posOrderId = parsedOrderId;
                    }

                    if (posEl.TryGetProperty("createdAt", out var cat)
                        && cat.ValueKind == JsonValueKind.String
                        && DateTimeOffset.TryParse(cat.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedCreatedAt))
                    {
                        createdAt = parsedCreatedAt;
                    }
                }

                if (createdAt is null
                    && root.TryGetProperty("createdAt", out var rootCreatedAt)
                    && rootCreatedAt.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(rootCreatedAt.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedRootCreatedAt))
                {
                    createdAt = parsedRootCreatedAt;
                }

                if (root.TryGetProperty("products", out var productsEl) && productsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in productsEl.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;

                        Guid productId = Guid.Empty;
                        string sku = string.Empty;
                        string name = string.Empty;

                        if (item.TryGetProperty("product", out var prodEl) && prodEl.ValueKind == JsonValueKind.Object)
                        {
                            if (prodEl.TryGetProperty("id", out var pidEl)
                                && pidEl.ValueKind == JsonValueKind.String
                                && Guid.TryParse(pidEl.GetString(), out var parsedPid))
                            {
                                productId = parsedPid;
                            }

                            if (prodEl.TryGetProperty("sku", out var skuEl) && skuEl.ValueKind == JsonValueKind.String)
                            {
                                sku = skuEl.GetString() ?? string.Empty;
                            }

                            if (prodEl.TryGetProperty("title", out var titleEl) && titleEl.ValueKind == JsonValueKind.String)
                            {
                                name = titleEl.GetString() ?? string.Empty;
                            }
                        }

                        var qty = item.TryGetProperty("quantity", out var qtyEl) && TryReadDecimal(qtyEl, out var parsedQty)
                            ? parsedQty
                            : 0m;
                        var lineTotal = item.TryGetProperty("total", out var totalEl) && TryReadDecimal(totalEl, out var parsedTotal)
                            ? parsedTotal
                            : 0m;

                        lines.Add(new ParsedDocLine(productId, sku, name, qty, lineTotal));
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed JSON details; header totals remain intact.
            }
        }

        return new ParsedAccountingDoc(
            row.Id,
            isReturn,
            isPos,
            row.Day,
            row.Total,
            row.PartnerId,
            row.PartnerTitle,
            cashAmount,
            cardAmount,
            discountAmount,
            posOrderId,
            createdAt,
            lines);
    }

    private static void AllocateDocumentPayments(
        ParsedAccountingDoc doc,
        bool isReturn,
        Dictionary<Guid, (decimal Cash, decimal Bank)> wholesalePayments,
        Dictionary<string, PaymentAccumulator> paymentMethods)
    {
        var sign = isReturn ? -1m : 1m;
        if (doc.IsPos)
        {
            if (doc.CashAmount > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "cash");
                acc.Amount += sign * doc.CashAmount;
                if (!isReturn) acc.Orders++;
            }

            if (doc.CardAmount > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "card_pos");
                acc.Amount += sign * doc.CardAmount;
                if (!isReturn) acc.Orders++;
            }

            var residual = doc.Total - doc.CashAmount - doc.CardAmount;
            if (residual != 0m)
            {
                var acc = GetOrAdd(paymentMethods, "other");
                acc.Amount += sign * residual;
                if (!isReturn && doc.CashAmount == 0m && doc.CardAmount == 0m)
                {
                    acc.Orders++;
                }
            }

            return;
        }

        var (paidCashRaw, paidBankRaw) = wholesalePayments.GetValueOrDefault(doc.Id);
        var remaining = doc.Total;
        var allocatedCash = Math.Min(Math.Max(0m, paidCashRaw), Math.Max(0m, remaining));
        remaining -= allocatedCash;
        var allocatedBank = Math.Min(Math.Max(0m, paidBankRaw), Math.Max(0m, remaining));
        remaining -= allocatedBank;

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

        if (remaining != 0m)
        {
            var acc = GetOrAdd(paymentMethods, "other");
            acc.Amount += sign * remaining;
            if (!isReturn && allocatedCash == 0m && allocatedBank == 0m)
            {
                acc.Orders++;
            }
        }
    }

    private static int ResolveDocumentHour(ParsedAccountingDoc doc)
    {
        if (doc.CreatedAt is { } createdAt)
        {
            return KyivTime.ToLocal(createdAt).Hour;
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
