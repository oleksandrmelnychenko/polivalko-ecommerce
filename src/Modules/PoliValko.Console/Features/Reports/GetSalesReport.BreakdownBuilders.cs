using System.Globalization;
using PoliValko.Catalog.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Reports;

internal static partial class GetSalesReport
{
    internal static List<SalesReportDayDto> BuildByDay(ResolvedReportQuery query, WindowMetrics current, WindowMetrics? previous)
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

            DateOnly? compareDate = null;
            if (query.CompareFrom is { } cmpFrom && query.CompareTo is { } cmpTo)
            {
                var candidate = cmpFrom.AddDays(i);
                if (candidate <= cmpTo)
                {
                    compareDate = candidate;
                }
            }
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

    private static (Guid Id, string Sku, string Name) ResolveProduct(
        ParsedAccountingDoc doc, ParsedDocLine line, ExternalCatalogResolution catalogMatches, bool allowSkuFallback = true)
    {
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

            if (allowSkuFallback && match is null && !string.IsNullOrEmpty(line.Sku))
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

        return (resolvedCatalogId, sku, name);
    }

    private static void AccumulateAccountingLine(
        ParsedAccountingDoc doc,
        ParsedDocLine line,
        bool isReturn,
        ExternalCatalogResolution catalogMatches,
        Dictionary<string, ProductAccumulator> products)
    {
        var sign = isReturn ? -1m : 1m;
        var (resolvedCatalogId, sku, name) = ResolveProduct(doc, line, catalogMatches);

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
}
