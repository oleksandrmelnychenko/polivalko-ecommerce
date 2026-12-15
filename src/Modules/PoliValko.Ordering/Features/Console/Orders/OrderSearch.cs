using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.Ordering.Domain;

namespace PoliValko.Ordering.Features.Console.Orders;

internal static class OrderSearch
{
    private static readonly SearchQueryOptions OrderQueryOptions = new(
        MaxTokens: 8,
        EnableSynonyms: true,
        EnableTransliteration: true,
        EnableKeyboardLayout: true,
        EnableBarcodeParsing: false,
        AllowSingleLetterFallback: false);

    /// <summary>
    /// Multi-token, UK/RU/EN transliteration &amp; keyboard-layout tolerant search across order number, customer/recipient
    /// contacts, delivery/pickup details, comments/internal notes, Navkolo ref, seller, and ordered products (name/SKU/slug).
    /// Preserves the single-letter guard so a single non-ASCII letter does not match buyer names.
    /// </summary>
    public static IQueryable<Order> MatchingNumberPhoneOrName(this IQueryable<Order> orders, string? q)
    {
        if (string.IsNullOrWhiteSpace(q))
        {
            return orders;
        }

        var trimmed = q.Trim();
        if (trimmed.Length == 1)
        {
            if (char.IsAsciiLetterOrDigit(trimmed[0]))
            {
                var singlePattern = SqlLike.Contains(trimmed);
                return orders.Where(o => EF.Functions.ILike(o.Number, singlePattern, SqlLike.Escape));
            }

            return orders.Where(_ => false);
        }

        var compactDigits = SqlLike.Digits(trimmed);
        if (IsPvOrderNumberQuery(trimmed, compactDigits))
        {
            var pvPattern = SqlLike.Contains("PV-" + compactDigits);
            return orders.Where(o =>
                EF.Functions.ILike(o.Number, pvPattern, SqlLike.Escape)
                || o.Number.Contains(compactDigits));
        }

        var phoneDigits = SearchTextNormalizer.ExtractPhoneSearchDigits(trimmed);
        var hasPhoneDigits = phoneDigits is not null;
        var phoneDigitsValue = phoneDigits ?? string.Empty;
        if (!trimmed.Any(char.IsLetter) && compactDigits.Length >= 4)
        {
            var digitsPattern = SqlLike.Contains(compactDigits);
            var rawPattern = SqlLike.Contains(trimmed);
            return orders.Where(o =>
                o.Number.Contains(compactDigits)
                || (hasPhoneDigits && (o.CustomerPhone.Contains(phoneDigitsValue)
                    || (o.RecipientPhone != null && o.RecipientPhone.Contains(phoneDigitsValue))))
                || (o.NavkoloOrderRef != null && o.NavkoloOrderRef.Contains(compactDigits))
                || (o.SellerTaxId != null && o.SellerTaxId.Contains(compactDigits))
                || (o.Comment != null && (o.Comment.Contains(compactDigits) || EF.Functions.ILike(o.Comment, rawPattern, SqlLike.Escape)))
                || (o.InternalNote != null && (o.InternalNote.Contains(compactDigits) || EF.Functions.ILike(o.InternalNote, rawPattern, SqlLike.Escape)))
                || o.Items.Any(i =>
                    EF.Functions.ILike(i.Sku.Replace("-", "").Replace(" ", ""), digitsPattern, SqlLike.Escape)
                    || (i.InternalCode != null && EF.Functions.ILike(i.InternalCode.Replace("-", "").Replace(" ", ""), digitsPattern, SqlLike.Escape))
                    || (i.SupplierSku != null && EF.Functions.ILike(i.SupplierSku.Replace("-", "").Replace(" ", ""), digitsPattern, SqlLike.Escape))
                    || EF.Functions.ILike(i.Name, rawPattern, SqlLike.Escape)));
        }

        var analyzed = SearchQueryAnalyzer.Analyze(trimmed, OrderQueryOptions);
        var tokens = analyzed.RequiredTokens.Count > 0
            ? analyzed.RequiredTokens
            : analyzed.OptionalStopWords;
        if (tokens.Count == 0)
        {
            var rawPattern = SqlLike.Contains(trimmed);
            return orders.Where(OrElse(MatchOrderHeaderPattern(rawPattern), AnyItem(MatchOrderItemPattern(rawPattern))));
        }

        var rawWords = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens)
        {
            var patterns = BuildTokenPatterns(token, rawWords, maxVariants: 6);
            Expression<Func<Order, bool>>? tokenPred = null;
            Expression<Func<OrderItem, bool>>? itemPred = null;

            foreach (var pattern in patterns)
            {
                var headerPred = MatchOrderHeaderPattern(pattern);
                tokenPred = tokenPred is null ? headerPred : OrElse(tokenPred, headerPred);

                var patItemPred = MatchOrderItemPattern(pattern);
                itemPred = itemPred is null ? patItemPred : OrElse(itemPred, patItemPred);
            }

            if (itemPred is not null)
            {
                var anyItemPred = AnyItem(itemPred);
                tokenPred = tokenPred is null ? anyItemPred : OrElse(tokenPred, anyItemPred);
            }

            var compact = token.Compact;
            if (compact.Length >= 3 && compact.Any(char.IsAsciiDigit))
            {
                var compactPattern = SqlLike.Contains(compact);
                Expression<Func<Order, bool>> codeMatch = o => o.Items.Any(i =>
                    EF.Functions.ILike(i.Sku.Replace("-", "").Replace(" ", ""), compactPattern, SqlLike.Escape)
                    || (i.SupplierSku != null && EF.Functions.ILike(i.SupplierSku.Replace("-", "").Replace(" ", ""), compactPattern, SqlLike.Escape))
                    || (i.InternalCode != null && EF.Functions.ILike(i.InternalCode.Replace("-", "").Replace(" ", ""), compactPattern, SqlLike.Escape)));
                tokenPred = tokenPred is null ? codeMatch : OrElse(tokenPred, codeMatch);
            }

            var tokenPhone = SearchTextNormalizer.ExtractPhoneSearchDigits(token.Original);
            if (tokenPhone is not null)
            {
                Expression<Func<Order, bool>> phonePred = o =>
                    o.CustomerPhone.Contains(tokenPhone)
                    || (o.RecipientPhone != null && o.RecipientPhone.Contains(tokenPhone));
                tokenPred = tokenPred is null ? phonePred : OrElse(tokenPred, phonePred);
            }

            var tokenDigits = SqlLike.Digits(token.Original);
            if (tokenDigits.Length >= 4 && !string.Equals(tokenDigits, token.Original, StringComparison.Ordinal))
            {
                Expression<Func<Order, bool>> digitsPred = o =>
                    o.Number.Contains(tokenDigits)
                    || (o.NavkoloOrderRef != null && o.NavkoloOrderRef.Contains(tokenDigits));
                tokenPred = tokenPred is null ? digitsPred : OrElse(tokenPred, digitsPred);
            }

            if (tokenPred is not null)
            {
                orders = orders.Where(tokenPred);
            }
        }

        return orders;
    }

    public static IQueryable<Order> OfCustomersMatching(this IQueryable<Order> orders, string? q)
    {
        if (string.IsNullOrWhiteSpace(q))
        {
            return orders;
        }

        var trimmed = q.Trim();
        var compactDigits = SqlLike.Digits(trimmed);
        var phoneDigits = SearchTextNormalizer.ExtractPhoneSearchDigits(trimmed);
        var hasPhoneDigits = phoneDigits is not null;
        var phoneDigitsValue = phoneDigits ?? string.Empty;

        IQueryable<Order> matchedOrders;
        if (IsPvOrderNumberQuery(trimmed, compactDigits))
        {
            var pvPattern = SqlLike.Contains("PV-" + compactDigits);
            matchedOrders = orders.Where(o =>
                EF.Functions.ILike(o.Number, pvPattern, SqlLike.Escape)
                || o.Number.Contains(compactDigits));
        }
        else if (!trimmed.Any(char.IsLetter) && compactDigits.Length >= 4)
        {
            matchedOrders = orders.Where(o =>
                (hasPhoneDigits && (o.CustomerPhone.Contains(phoneDigitsValue)
                    || (o.RecipientPhone != null && o.RecipientPhone.Contains(phoneDigitsValue))))
                || o.Number.Contains(compactDigits));
        }
        else
        {
            var analyzed = SearchQueryAnalyzer.Analyze(trimmed, OrderQueryOptions);
            var tokens = analyzed.RequiredTokens.Count > 0
                ? analyzed.RequiredTokens
                : analyzed.OptionalStopWords;
            if (tokens.Count == 0)
            {
                var rawPattern = SqlLike.Contains(trimmed);
                matchedOrders = orders.Where(MatchCustomerOrderPattern(rawPattern));
            }
            else
            {
                var rawWords = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                matchedOrders = orders;
                foreach (var token in tokens)
                {
                    var patterns = BuildTokenPatterns(token, rawWords, maxVariants: 6);
                    Expression<Func<Order, bool>>? tokenPred = null;

                    foreach (var pattern in patterns)
                    {
                        var pred = MatchCustomerOrderPattern(pattern);
                        tokenPred = tokenPred is null ? pred : OrElse(tokenPred, pred);
                    }

                    var tokenPhone = SearchTextNormalizer.ExtractPhoneSearchDigits(token.Original);
                    if (tokenPhone is not null)
                    {
                        Expression<Func<Order, bool>> phonePred = o =>
                            o.CustomerPhone.Contains(tokenPhone)
                            || (o.RecipientPhone != null && o.RecipientPhone.Contains(tokenPhone));
                        tokenPred = tokenPred is null ? phonePred : OrElse(tokenPred, phonePred);
                    }

                    var tokenDigits = SqlLike.Digits(token.Original);
                    if (tokenDigits.Length >= 4 && !string.Equals(tokenDigits, token.Original, StringComparison.Ordinal))
                    {
                        Expression<Func<Order, bool>> numPred = o => o.Number.Contains(tokenDigits);
                        tokenPred = tokenPred is null ? numPred : OrElse(tokenPred, numPred);
                    }

                    if (tokenPred is not null)
                    {
                        matchedOrders = matchedOrders.Where(tokenPred);
                    }
                }
            }
        }

        var phones = matchedOrders.Select(o => o.CustomerPhone);
        return orders.Where(o => phones.Contains(o.CustomerPhone));
    }

    public static IOrderedQueryable<Order> OrderByRelevance(this IQueryable<Order> orders, string? q)
    {
        if (string.IsNullOrWhiteSpace(q))
        {
            return orders.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id);
        }

        var trimmed = q.Trim();
        var exactUpper = trimmed.ToUpperInvariant();
        var compactDigits = SqlLike.Digits(trimmed);
        var hasCompactDigits = compactDigits.Length >= 4;
        var hasPvNumber = hasCompactDigits && (!trimmed.Any(char.IsLetter) || IsPvOrderNumberQuery(trimmed, compactDigits));
        var pvNumber = hasPvNumber ? "PV-" + compactDigits : string.Empty;
        var phoneDigits = SearchTextNormalizer.ExtractPhoneSearchDigits(trimmed);
        var hasPhoneDigits = phoneDigits is not null;
        var phoneDigitsValue = phoneDigits ?? string.Empty;
        var analyzed = SearchQueryAnalyzer.Analyze(trimmed, OrderQueryOptions);
        var primaryStemPattern = analyzed.RequiredTokens.Count > 0
            ? SqlLike.Contains(analyzed.RequiredTokens[0].Stem)
            : SqlLike.Contains(trimmed);
        var fullPattern = SqlLike.Contains(trimmed);

        return orders
            .OrderBy(o =>
                o.Number == exactUpper || (hasPvNumber && o.Number == pvNumber)
                    ? 0
                    : (hasCompactDigits && o.Number.Contains(compactDigits))
                      || (hasPhoneDigits && (o.CustomerPhone.Contains(phoneDigitsValue)
                          || (o.RecipientPhone != null && o.RecipientPhone.Contains(phoneDigitsValue))))
                        ? 1
                        : EF.Functions.ILike(o.CustomerName, fullPattern, SqlLike.Escape)
                          || EF.Functions.ILike(o.CustomerName, primaryStemPattern, SqlLike.Escape)
                          || (o.CustomerEmail != null && EF.Functions.ILike(o.CustomerEmail, fullPattern, SqlLike.Escape))
                            ? 2
                            : 3)
            .ThenByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id);
    }

    internal static string[] BuildTokenPatterns(AnalyzedToken token, string[]? rawWords = null, int maxVariants = 6)
    {
        var basePatterns = SqlSearch.TokenLikePatterns(token, maxVariants);
        if (rawWords is null || rawWords.Length == 0 || basePatterns.Length >= maxVariants)
        {
            return basePatterns;
        }

        var result = new List<string>(basePatterns);
        var seen = new HashSet<string>(basePatterns, StringComparer.Ordinal);
        foreach (var rawWord in rawWords)
        {
            if (result.Count >= maxVariants)
            {
                break;
            }

            var lower = rawWord.Trim().ToLowerInvariant();
            if (lower.Length < 2)
            {
                continue;
            }

            if (string.Equals(SearchTextNormalizer.Normalize(lower), token.Normalized, StringComparison.Ordinal))
            {
                var rawPattern = SqlLike.Contains(lower);
                if (seen.Add(rawPattern))
                {
                    result.Add(rawPattern);
                }
            }
        }

        return result.ToArray();
    }

    internal static Expression<Func<T, bool>> OrElse<T>(Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
    {
        var parameter = left.Parameters[0];
        var replaced = new ParameterReplacer(right.Parameters[0], parameter).Visit(right.Body);
        return Expression.Lambda<Func<T, bool>>(Expression.OrElse(left.Body, replaced), parameter);
    }

    private static bool IsPvOrderNumberQuery(string trimmed, string compactDigits)
    {
        if (compactDigits.Length < 3 || !trimmed.StartsWith("pv", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        for (var i = 2; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (!char.IsAsciiDigit(c) && c is not ('-' or ' ' or '\t'))
            {
                return false;
            }
        }

        return true;
    }

    private static Expression<Func<Order, bool>> AnyItem(Expression<Func<OrderItem, bool>> itemPredicate)
    {
        var orderParam = Expression.Parameter(typeof(Order), "o");
        var itemsProp = Expression.Property(orderParam, nameof(Order.Items));
        var call = Expression.Call(typeof(Enumerable), nameof(Enumerable.Any), [typeof(OrderItem)], itemsProp, itemPredicate);
        return Expression.Lambda<Func<Order, bool>>(call, orderParam);
    }

    private static Expression<Func<Order, bool>> MatchOrderHeaderPattern(string pattern) =>
        o => EF.Functions.ILike(o.Number, pattern, SqlLike.Escape)
            || EF.Functions.ILike(o.CustomerName, pattern, SqlLike.Escape)
            || (o.CustomerEmail != null && EF.Functions.ILike(o.CustomerEmail, pattern, SqlLike.Escape))
            || (o.RecipientName != null && EF.Functions.ILike(o.RecipientName, pattern, SqlLike.Escape))
            || (o.SettlementName != null && EF.Functions.ILike(o.SettlementName, pattern, SqlLike.Escape))
            || (o.WarehouseName != null && EF.Functions.ILike(o.WarehouseName, pattern, SqlLike.Escape))
            || (o.DeliveryAddress != null && EF.Functions.ILike(o.DeliveryAddress, pattern, SqlLike.Escape))
            || (o.PickupAddress != null && EF.Functions.ILike(o.PickupAddress, pattern, SqlLike.Escape))
            || (o.Comment != null && EF.Functions.ILike(o.Comment, pattern, SqlLike.Escape))
            || (o.InternalNote != null && EF.Functions.ILike(o.InternalNote, pattern, SqlLike.Escape))
            || (o.NavkoloOrderRef != null && EF.Functions.ILike(o.NavkoloOrderRef, pattern, SqlLike.Escape))
            || EF.Functions.ILike(o.SellerName, pattern, SqlLike.Escape)
            || (o.SellerTaxId != null && EF.Functions.ILike(o.SellerTaxId, pattern, SqlLike.Escape));

    private static Expression<Func<OrderItem, bool>> MatchOrderItemPattern(string pattern) =>
        i => EF.Functions.ILike(i.Name, pattern, SqlLike.Escape)
            || EF.Functions.ILike(i.Sku, pattern, SqlLike.Escape)
            || (i.InternalCode != null && EF.Functions.ILike(i.InternalCode, pattern, SqlLike.Escape))
            || (i.SupplierSku != null && EF.Functions.ILike(i.SupplierSku, pattern, SqlLike.Escape))
            || EF.Functions.ILike(i.Slug, pattern, SqlLike.Escape);

    private static Expression<Func<Order, bool>> MatchCustomerOrderPattern(string pattern) =>
        o => EF.Functions.ILike(o.CustomerName, pattern, SqlLike.Escape)
            || (o.CustomerEmail != null && EF.Functions.ILike(o.CustomerEmail, pattern, SqlLike.Escape))
            || EF.Functions.ILike(o.Number, pattern, SqlLike.Escape)
            || (o.RecipientName != null && EF.Functions.ILike(o.RecipientName, pattern, SqlLike.Escape))
            || (o.SettlementName != null && EF.Functions.ILike(o.SettlementName, pattern, SqlLike.Escape))
            || (o.WarehouseName != null && EF.Functions.ILike(o.WarehouseName, pattern, SqlLike.Escape))
            || (o.DeliveryAddress != null && EF.Functions.ILike(o.DeliveryAddress, pattern, SqlLike.Escape));

    private sealed class ParameterReplacer(ParameterExpression source, ParameterExpression target) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node == source ? target : base.VisitParameter(node);
    }
}
