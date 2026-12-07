using System.Linq.Expressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Content.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.Infrastructure.Web;
using PoliValko.SharedKernel;

namespace PoliValko.Content.Features.ServiceRequests.Console;

internal static class ListServiceRequests
{
    private static readonly SearchQueryOptions ServiceRequestSearchOptions = new(
        MaxTokens: 8,
        EnableSynonyms: true,
        EnableTransliteration: true,
        EnableKeyboardLayout: true,
        EnableBarcodeParsing: false,
        AllowSingleLetterFallback: false);

    public static async Task<Results<Ok<PagedResponse<ConsoleServiceRequestDto>>, ValidationProblem>> HandleAsync(
        [AsParameters] ConsoleServiceRequestQuery query,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (!QueryEnum.TryParse<ServiceRequestStatus>(query.Status, out var status))
        {
            errors["status"] = [$"Допустимі значення: {QueryEnum.Allowed<ServiceRequestStatus>()}."];
        }

        if (query.From is { } startDay && query.To is { } endDay && startDay > endDay)
        {
            errors["from"] = ["Дата «з» не може бути пізнішою за дату «по»."];
        }

        string? directionCode = null;
        if (!string.IsNullOrWhiteSpace(query.Direction))
        {
            var dirTrimmed = query.Direction.Trim();
            var matchedDir = ServiceDirections.All.FirstOrDefault(d =>
                string.Equals(d.Code, dirTrimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(d.Slug, dirTrimmed, StringComparison.OrdinalIgnoreCase));
            if (matchedDir is null)
            {
                errors["direction"] = [$"Допустимі значення: {string.Join(", ", ServiceDirections.All.Select(d => d.Code))}."];
            }
            else
            {
                directionCode = matchedDir.Code;
            }
        }

        var sort = ConsoleServiceRequestSorts.Newest;
        if (!string.IsNullOrWhiteSpace(query.Sort))
        {
            var knownSort = ConsoleServiceRequestSorts.All.FirstOrDefault(s => string.Equals(s, query.Sort.Trim(), StringComparison.OrdinalIgnoreCase));
            if (knownSort is null)
            {
                errors["sort"] = [$"Допустимі значення: {string.Join(", ", ConsoleServiceRequestSorts.All)}."];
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

        var requests = db.Set<ServiceRequest>().AsNoTracking();
        if (status is { } wanted)
        {
            requests = requests.Where(r => r.Status == wanted);
        }

        if (directionCode is not null)
        {
            requests = requests.Where(r => r.DirectionCode == directionCode || r.AdditionalDirectionCodes.Contains(directionCode));
        }

        if (query.From is { } from)
        {
            var since = KyivTime.StartOfDay(from);
            requests = requests.Where(r => r.CreatedAt >= since);
        }

        if (query.To is { } to)
        {
            var until = KyivTime.StartOfDay(to.AddDays(1));
            requests = requests.Where(r => r.CreatedAt < until);
        }

        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            requests = ApplySearch(requests, query.Q);
        }

        var page = PageRequest.From(query.Page, query.PageSize);
        var total = await requests.CountAsync(ct);

        var sorted = sort switch
        {
            ConsoleServiceRequestSorts.Oldest => requests.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id),
            ConsoleServiceRequestSorts.NameAsc => requests.OrderBy(r => r.Name.ToLower()).ThenByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id),
            ConsoleServiceRequestSorts.NameDesc => requests.OrderByDescending(r => r.Name.ToLower()).ThenByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id),
            _ => requests.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id),
        };

        var rows = await sorted.Skip(page.Skip).Take(page.PageSize).ToListAsync(ct);
        return TypedResults.Ok(PagedResponse<ConsoleServiceRequestDto>.Create(rows.Select(ConsoleServiceRequestMapping.ToDto).ToList(), page, total));
    }

    private static IQueryable<ServiceRequest> ApplySearch(IQueryable<ServiceRequest> requests, string q)
    {
        var trimmed = q.Trim();
        var phoneDigits = SearchTextNormalizer.ExtractPhoneSearchDigits(trimmed);
        var compactDigits = SqlLike.Digits(trimmed);
        if (!trimmed.Any(char.IsLetter) && compactDigits.Length >= 4)
        {
            var hasPhone = phoneDigits is not null;
            var phoneValue = phoneDigits ?? string.Empty;
            var rawPattern = SqlLike.Contains(trimmed);
            return requests.Where(r =>
                (hasPhone && r.Phone.Contains(phoneValue))
                || (r.Comment != null && EF.Functions.ILike(r.Comment, rawPattern, SqlLike.Escape)));
        }

        var analyzed = SearchQueryAnalyzer.Analyze(trimmed, ServiceRequestSearchOptions);
        var tokens = analyzed.RequiredTokens.Count > 0 ? analyzed.RequiredTokens : analyzed.OptionalStopWords;
        if (tokens.Count == 0)
        {
            var rawPattern = SqlLike.Contains(trimmed);
            return requests.Where(MatchPattern(rawPattern));
        }

        foreach (var token in tokens)
        {
            var patterns = SqlSearch.TokenLikePatterns(token, maxVariants: 6);
            Expression<Func<ServiceRequest, bool>>? tokenPred = null;
            foreach (var pattern in patterns)
            {
                var pred = MatchPattern(pattern);
                tokenPred = tokenPred is null ? pred : OrElse(tokenPred, pred);
            }

            // Also match human-readable service direction names (e.g. "автополив", "газон", "дизайн")
            var matchedDirCodes = FindMatchingDirectionCodes(token);
            if (matchedDirCodes.Length > 0)
            {
                Expression<Func<ServiceRequest, bool>> dirPred = r => matchedDirCodes.Contains(r.DirectionCode);
                foreach (var code in matchedDirCodes)
                {
                    var dirCode = code;
                    dirPred = OrElse(dirPred, r => r.AdditionalDirectionCodes.Contains(dirCode));
                }

                tokenPred = tokenPred is null ? dirPred : OrElse(tokenPred, dirPred);
            }

            var tokenPhone = SearchTextNormalizer.ExtractPhoneSearchDigits(token.Original);
            if (tokenPhone is not null)
            {
                Expression<Func<ServiceRequest, bool>> phonePred = r => r.Phone.Contains(tokenPhone);
                tokenPred = tokenPred is null ? phonePred : OrElse(tokenPred, phonePred);
            }

            if (tokenPred is not null)
            {
                requests = requests.Where(tokenPred);
            }
        }

        return requests;
    }

    private static string[] FindMatchingDirectionCodes(AnalyzedToken token)
    {
        var forms = new List<string>(1 + token.LayoutVariants.Length + token.TranslitVariants.Length + token.Synonyms.Length)
        {
            token.Stem,
        };
        forms.AddRange(token.LayoutVariants);
        forms.AddRange(token.TranslitVariants);
        forms.AddRange(token.Synonyms);

        var matched = new List<string>();
        foreach (var dir in ServiceDirections.All)
        {
            var hay = SearchTextNormalizer.Normalize($"{dir.Code} {dir.Name} {dir.Slug}");
            if (forms.Any(f => f.Length >= 2 && hay.Contains(f, StringComparison.Ordinal)))
            {
                matched.Add(dir.Code);
            }
        }

        return matched.ToArray();
    }

    private static Expression<Func<ServiceRequest, bool>> MatchPattern(string pattern) =>
        r => EF.Functions.ILike(r.Name, pattern, SqlLike.Escape)
            || EF.Functions.ILike(r.DirectionCode, pattern, SqlLike.Escape)
            || (r.Comment != null && EF.Functions.ILike(r.Comment, pattern, SqlLike.Escape));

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
