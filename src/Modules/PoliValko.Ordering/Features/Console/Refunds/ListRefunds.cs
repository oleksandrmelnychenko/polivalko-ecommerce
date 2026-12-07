using System.Linq.Expressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;
using PoliValko.Ordering.Domain;
using PoliValko.Ordering.Features.Console.Orders;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Console.Refunds;

internal static class ListRefunds
{
    private static readonly SearchQueryOptions RefundQueryOptions = new(
        MaxTokens: 8,
        EnableSynonyms: true,
        EnableTransliteration: true,
        EnableKeyboardLayout: true,
        EnableBarcodeParsing: false,
        AllowSingleLetterFallback: false);

    public static async Task<Results<Ok<PagedResponse<ConsoleRefundRowDto>>, ValidationProblem>> HandleAsync(
        [AsParameters] ConsoleRefundQuery query,
        PoliValkoDbContext db,
        IRefundReceiptStatuses receipts,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (!QueryEnum.TryParse<RefundStatus>(query.Status, out var status))
        {
            errors["status"] = [$"Допустимі значення: {QueryEnum.Allowed<RefundStatus>()}."];
        }

        if (query.From is { } start && query.To is { } end && start > end)
        {
            errors["from"] = ["Дата «з» не може бути пізнішою за дату «по»."];
        }

        RefundMethod? methodFilter = null;
        if (!string.IsNullOrWhiteSpace(query.Channel))
        {
            switch (query.Channel.Trim().ToLowerInvariant())
            {
                case "card":
                case "provider":
                    methodFilter = RefundMethod.Provider;
                    break;
                case "offline":
                case "manual":
                case "cash":
                    methodFilter = RefundMethod.Manual;
                    break;
                default:
                    errors["channel"] = ["Допустимі значення: card, offline, manual."];
                    break;
            }
        }

        var sort = ConsoleRefundSorts.Newest;
        if (!string.IsNullOrWhiteSpace(query.Sort))
        {
            var known = ConsoleRefundSorts.All.FirstOrDefault(s => string.Equals(s, query.Sort.Trim(), StringComparison.OrdinalIgnoreCase));
            if (known is null)
            {
                errors["sort"] = [$"Допустимі значення: {string.Join(", ", ConsoleRefundSorts.All)}."];
            }
            else
            {
                sort = known;
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var refunds = db.Set<OrderRefund>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            var matchingOrderIds = db.Set<Order>().AsNoTracking()
                .MatchingNumberPhoneOrName(query.Q)
                .Select(o => o.Id);
            var refundTextMatch = BuildRefundTextMatch(db.Set<OrderRefund>().AsNoTracking(), query.Q)
                .Select(r => r.Id);
            refunds = refunds.Where(r => matchingOrderIds.Contains(r.OrderId) || refundTextMatch.Contains(r.Id));
        }

        if (status is { } wanted)
        {
            refunds = refunds.Where(r => r.Status == wanted);
        }

        if (methodFilter is { } method)
        {
            refunds = refunds.Where(r => r.Method == method);
        }

        if (query.From is { } from)
        {
            var since = KyivTime.StartOfDay(from);
            refunds = refunds.Where(r => r.CreatedAt >= since);
        }

        if (query.To is { } to)
        {
            var until = KyivTime.StartOfDay(to.AddDays(1));
            refunds = refunds.Where(r => r.CreatedAt < until);
        }

        var page = PageRequest.From(query.Page, query.PageSize);
        var total = await refunds.CountAsync(ct);

        var sortedRefunds = sort switch
        {
            ConsoleRefundSorts.Oldest => refunds.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id),
            ConsoleRefundSorts.AmountDesc => refunds.OrderByDescending(r => r.Amount).ThenByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id),
            ConsoleRefundSorts.AmountAsc => refunds.OrderBy(r => r.Amount).ThenByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id),
            _ => refunds.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id),
        };

        var rows = await sortedRefunds
            .Skip(page.Skip)
            .Take(page.PageSize)
            .Join(db.Set<Order>(), r => r.OrderId, o => o.Id, (r, o) => new
            {
                r.Id,
                o.Number,
                r.CreatedAt,
                r.Amount,
                r.Method,
                r.Status,
                r.Reason,
                r.RequestedBy,
            })
            .ToListAsync(ct);

        var receiptStatuses = await receipts.GetAsync(rows.Select(r => r.Id).ToList(), ct);
        var orderedRows = sort switch
        {
            ConsoleRefundSorts.Oldest => rows.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id),
            ConsoleRefundSorts.AmountDesc => rows.OrderByDescending(r => r.Amount).ThenByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id),
            ConsoleRefundSorts.AmountAsc => rows.OrderBy(r => r.Amount).ThenByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id),
            _ => rows.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id),
        };

        var items = orderedRows
            .Select(r => new ConsoleRefundRowDto(
                r.Id,
                r.Number,
                r.CreatedAt,
                MoneyDto.Hryvnia(r.Amount),
                r.Method == RefundMethod.Provider ? RefundChannel.Card : RefundChannel.Offline,
                r.Status,
                r.Reason,
                r.RequestedBy,
                receiptStatuses.GetValueOrDefault(r.Id)))
            .ToList();
        return TypedResults.Ok(PagedResponse<ConsoleRefundRowDto>.Create(items, page, total));
    }

    private static IQueryable<OrderRefund> BuildRefundTextMatch(IQueryable<OrderRefund> source, string q)
    {
        var trimmed = q.Trim();
        if (trimmed.Length < 2)
        {
            return source.Where(_ => false);
        }

        var analyzed = SearchQueryAnalyzer.Analyze(trimmed, RefundQueryOptions);
        var tokens = analyzed.RequiredTokens.Count > 0 ? analyzed.RequiredTokens : analyzed.OptionalStopWords;
        if (tokens.Count == 0)
        {
            var rawPattern = SqlLike.Contains(trimmed);
            return source.Where(MatchRefundPattern(rawPattern));
        }

        var rawWords = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens)
        {
            var patterns = OrderSearch.BuildTokenPatterns(token, rawWords, maxVariants: 6);
            Expression<Func<OrderRefund, bool>>? tokenPred = null;
            foreach (var pattern in patterns)
            {
                var pred = MatchRefundPattern(pattern);
                tokenPred = tokenPred is null ? pred : OrderSearch.OrElse(tokenPred, pred);
            }

            if (tokenPred is not null)
            {
                source = source.Where(tokenPred);
            }
        }

        return source;
    }

    private static Expression<Func<OrderRefund, bool>> MatchRefundPattern(string pattern) =>
        r => EF.Functions.ILike(r.Reason, pattern, SqlLike.Escape)
            || EF.Functions.ILike(r.RequestedBy, pattern, SqlLike.Escape)
            || (r.Error != null && EF.Functions.ILike(r.Error, pattern, SqlLike.Escape))
            || (r.ProviderRef != null && EF.Functions.ILike(r.ProviderRef, pattern, SqlLike.Escape));
}
