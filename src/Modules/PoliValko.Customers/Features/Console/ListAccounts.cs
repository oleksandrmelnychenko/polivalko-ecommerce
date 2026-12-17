using PoliValko.Infrastructure.Security.Permissions;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Customers.Contracts;
using PoliValko.Customers.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.SharedKernel;

namespace PoliValko.Customers.Features.Console;

internal static class ListAccounts
{
    private static readonly SearchQueryOptions AccountSearchOptions = new(
        MaxTokens: 8,
        EnableSynonyms: false,
        EnableTransliteration: true,
        EnableKeyboardLayout: true,
        EnableBarcodeParsing: false,
        AllowSingleLetterFallback: false);

    public static async Task<Results<Ok<PagedResponse<ConsoleAccountDto>>, ValidationProblem>> HandleAsync(
        [AsParameters] ConsoleAccountQuery query,
        PoliValkoDbContext db,
        HttpContext http,
        ICustomerOrderHistory orders,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var now = time.GetUtcNow();
        var status = string.IsNullOrWhiteSpace(query.Status) ? ConsoleAccountStatuses.All : query.Status.Trim().ToLowerInvariant();
        if (!ConsoleAccountStatuses.Values.Contains(status, StringComparer.Ordinal))
        {
            errors["status"] = [$"Допустимі значення: {string.Join(", ", ConsoleAccountStatuses.Values)}."];
        }

        var sort = ConsoleAccountSorts.Newest;
        if (!string.IsNullOrWhiteSpace(query.Sort))
        {
            var knownSort = ConsoleAccountSorts.All.FirstOrDefault(s => string.Equals(s, query.Sort.Trim(), StringComparison.OrdinalIgnoreCase));
            if (knownSort is null)
            {
                errors["sort"] = [$"Допустимі значення: {string.Join(", ", ConsoleAccountSorts.All)}."];
            }
            else
            {
                sort = knownSort;
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var customers = db.Set<Customer>().AsNoTracking();
        customers = status switch
        {
            ConsoleAccountStatuses.Confirmed => customers.Where(c => c.EmailConfirmedAt != null),
            ConsoleAccountStatuses.Unconfirmed => customers.Where(c => c.EmailConfirmedAt == null),
            ConsoleAccountStatuses.Locked => customers.Where(c => c.BlockedAt != null || c.LockoutEnd > now),
            _ => customers,
        };

        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            customers = ApplySearch(customers, db.Set<CustomerAddress>().AsNoTracking(), query.Q);
        }

        var page = PageRequest.From(query.Page, query.PageSize);
        var total = await customers.CountAsync(ct);

        var sorted = sort switch
        {
            ConsoleAccountSorts.Oldest => customers.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id),
            ConsoleAccountSorts.NameAsc => customers.OrderBy(c => c.Name.ToLower()).ThenByDescending(c => c.CreatedAt).ThenBy(c => c.Id),
            ConsoleAccountSorts.NameDesc => customers.OrderByDescending(c => c.Name.ToLower()).ThenByDescending(c => c.CreatedAt).ThenBy(c => c.Id),
            ConsoleAccountSorts.EmailAsc => customers.OrderBy(c => c.NormalizedEmail).ThenBy(c => c.Id),
            ConsoleAccountSorts.EmailDesc => customers.OrderByDescending(c => c.NormalizedEmail).ThenBy(c => c.Id),
            _ => customers.OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Id),
        };

        var rows = await sorted.Skip(page.Skip).Take(page.PageSize).ToListAsync(ct);
        var counts = await http.IsStaffAdminAsync(ct) ? await orders.CountOrdersAsync(rows.Select(r => r.Id).ToList(), ct) : null;
        var items = rows.Select(c => ConsoleAccountMapping.ToDto(c, counts?.GetValueOrDefault(c.Id), now)).ToList();
        return TypedResults.Ok(PagedResponse<ConsoleAccountDto>.Create(items, page, total));
    }

    private static IQueryable<Customer> ApplySearch(
        IQueryable<Customer> customers,
        IQueryable<CustomerAddress> addresses,
        string q)
    {
        var trimmed = q.Trim();
        var phoneDigits = SearchTextNormalizer.ExtractPhoneSearchDigits(trimmed);
        var compactDigits = SqlLike.Digits(trimmed);
        if (!trimmed.Any(char.IsLetter) && compactDigits.Length >= 4)
        {
            var hasPhone = phoneDigits is not null;
            var phoneValue = phoneDigits ?? string.Empty;
            var rawPattern = SqlLike.Contains(trimmed);
            return customers.Where(c =>
                (hasPhone && c.Phone != null && c.Phone.Contains(phoneValue))
                || EF.Functions.ILike(c.Email, rawPattern, SqlLike.Escape)
                || addresses.Any(a => a.CustomerId == c.Id
                    && ((a.WarehouseName != null && EF.Functions.ILike(a.WarehouseName, rawPattern, SqlLike.Escape))
                        || (a.House != null && EF.Functions.ILike(a.House, rawPattern, SqlLike.Escape)))));
        }

        var analyzed = SearchQueryAnalyzer.Analyze(trimmed, AccountSearchOptions);
        var tokens = analyzed.RequiredTokens.Count > 0 ? analyzed.RequiredTokens : analyzed.OptionalStopWords;
        if (tokens.Count == 0)
        {
            var rawPattern = SqlLike.Contains(trimmed);
            return customers.Where(MatchPattern(addresses, rawPattern));
        }

        var rawWords = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens)
        {
            var patterns = BuildTokenPatterns(token, rawWords, maxVariants: 6);
            Expression<Func<Customer, bool>>? tokenPred = null;
            foreach (var pattern in patterns)
            {
                var pred = MatchPattern(addresses, pattern);
                tokenPred = tokenPred is null ? pred : OrElse(tokenPred, pred);
            }

            var tokenPhone = SearchTextNormalizer.ExtractPhoneSearchDigits(token.Original);
            if (tokenPhone is not null)
            {
                Expression<Func<Customer, bool>> phonePred = c => c.Phone != null && c.Phone.Contains(tokenPhone);
                tokenPred = tokenPred is null ? phonePred : OrElse(tokenPred, phonePred);
            }

            if (tokenPred is not null)
            {
                customers = customers.Where(tokenPred);
            }
        }

        return customers;
    }

    private static Expression<Func<Customer, bool>> MatchPattern(IQueryable<CustomerAddress> addresses, string pattern) =>
        c => EF.Functions.ILike(c.Email, pattern, SqlLike.Escape)
            || EF.Functions.ILike(c.Name, pattern, SqlLike.Escape)
            || addresses.Any(a => a.CustomerId == c.Id
                && (EF.Functions.ILike(a.SettlementName, pattern, SqlLike.Escape)
                    || (a.WarehouseName != null && EF.Functions.ILike(a.WarehouseName, pattern, SqlLike.Escape))
                    || (a.Street != null && EF.Functions.ILike(a.Street, pattern, SqlLike.Escape))
                    || (a.Label != null && EF.Functions.ILike(a.Label, pattern, SqlLike.Escape))));

    private static string[] BuildTokenPatterns(AnalyzedToken token, string[] rawWords, int maxVariants)
    {
        var basePatterns = SqlSearch.TokenLikePatterns(token, maxVariants);
        if (basePatterns.Length >= maxVariants)
        {
            return basePatterns;
        }

        var list = new List<string>(basePatterns);
        var seen = new HashSet<string>(basePatterns, StringComparer.Ordinal);
        foreach (var rawWord in rawWords)
        {
            if (list.Count >= maxVariants)
            {
                break;
            }

            var lower = rawWord.Trim().ToLowerInvariant();
            if (lower.Length >= 2 && string.Equals(SearchTextNormalizer.Normalize(lower), token.Normalized, StringComparison.Ordinal))
            {
                var p = SqlLike.Contains(lower);
                if (seen.Add(p))
                {
                    list.Add(p);
                }
            }
        }

        return list.ToArray();
    }

    private static Expression<Func<T, bool>> OrElse<T>(Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
    {
        var parameter = left.Parameters[0];
        var replaced = new ParameterReplacer(right.Parameters[0], parameter).Visit(right.Body);
        return Expression.Lambda<Func<T, bool>>(Expression.OrElse(left.Body, replaced), parameter);
    }

    private sealed class ParameterReplacer(ParameterExpression source, ParameterExpression target) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node == source ? target : base.VisitParameter(node);
    }
}
