using System.Linq.Expressions;
using PoliValko.Delivery.Integrations.NovaPoshta;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Delivery.Features.Directory;

internal static class NovaPoshtaSearchHelper
{
    private static readonly (string Alias, string Ukrainian)[] SettlementAliases =
    [
        // Russian -> Ukrainian city/region names (prefix-matched)
        ("киев", "київ"),
        ("харьков", "харків"),
        ("днепр", "дніпро"),
        ("днепропетровск", "дніпро"),
        ("днепродзержинск", "кам'янське"),
        ("одесс", "одес"),
        ("львов", "львів"),
        ("запорож", "запоріж"),
        ("николаев", "миколаїв"),
        ("ровно", "рівне"),
        ("ровенск", "рівненськ"),
        ("ирпен", "ірпін"),
        ("винниц", "вінниц"),
        ("черновц", "чернівц"),
        ("черновиц", "чернівец"),
        ("ивано-франк", "івано-франк"),
        ("тернопол", "тернопіл"),
        ("хмельницк", "хмельниц"),
        ("луцк", "луцьк"),
        ("чернигов", "чернігів"),
        ("черкасс", "черкас"),
        ("кривой рог", "кривий ріг"),
        ("белая церков", "біла церкв"),
        ("белоцерков", "білоцерків"),
        ("бровары", "бровар"),
        ("бориспол", "бориспіль"),
        ("кременчуг", "кременчук"),
        ("кропивницк", "кропивниц"),
        ("кировоград", "кропивницьк"),
        ("сумы", "суми"),
        ("каменск", "кам'янськ"),
        ("каменец", "кам'янець"),
        ("белгород", "білгород"),
        ("мариупол", "маріуполь"),
        ("мелитопол", "мелітополь"),
        ("никопол", "нікополь"),
        ("вышгород", "вишгород"),
        ("вишневое", "вишневе"),
        ("обухов", "обухів"),
        ("фастов", "фастів"),
        ("васильков", "васильків"),
        ("черноморск", "чорноморськ"),
        ("ильичевск", "чорноморськ"),
        ("северодонецк", "сіверськодонецьк"),
        ("житомир", "житомир"),
        ("полтав", "полтав"),
        ("херсон", "херсон"),
        ("ужгород", "ужгород"),
        // English/Latin -> Ukrainian
        ("kyiv", "київ"),
        ("kiev", "київ"),
        ("kharkiv", "харків"),
        ("kharkov", "харків"),
        ("dnipro", "дніпро"),
        ("odesa", "одеса"),
        ("odessa", "одеса"),
        ("lviv", "львів"),
        ("zaporizh", "запоріж"),
        ("mykolaiv", "миколаїв"),
        ("nikolaev", "миколаїв"),
        ("rivne", "рівне"),
        ("rovno", "рівне"),
        ("irpin", "ірпінь"),
        ("bucha", "буча"),
        ("hostomel", "гостомель"),
        ("vorzel", "ворзель"),
        ("boryspil", "бориспіль"),
        ("brovary", "бровари"),
        ("vinnytsia", "вінниця"),
        ("vinnitsa", "вінниця"),
        ("chernivtsi", "чернівці"),
        ("ternopil", "тернопіль"),
        ("khmelnytskyi", "хмельницький"),
        ("lutsk", "луцьк"),
        ("uzhhorod", "ужгород"),
        ("chernihiv", "чернігів"),
        ("cherkasy", "черкаси"),
        ("poltava", "полтава"),
        ("zhytomyr", "житомир"),
        ("sumy", "суми"),
        ("kherson", "херсон"),
        ("kropyvnytskyi", "кропивницький"),
        ("kremenchuk", "кременчук"),
        ("kryvyi rih", "кривий ріг"),
        ("bila tserkva", "біла церква"),
    ];

    private static readonly Dictionary<string, string> WarehouseKeywordAliases = new(StringComparer.Ordinal)
    {
        ["отделение"] = "відділення",
        ["отделен"] = "відділен",
        ["отд"] = "відділ",
        ["почтомат"] = "поштомат",
        ["почтам"] = "поштомат",
        ["branch"] = "відділення",
        ["postomat"] = "поштомат",
        ["locker"] = "поштомат",
        ["ул"] = "вул",
        ["улица"] = "вул",
        ["проспект"] = "просп",
        ["бульвар"] = "бульв",
        ["переулок"] = "пров",
        ["площадь"] = "пл",
    };

    public static (string Primary, string[] Variants) ExpandSettlementTerms(string? rawQuery)
    {
        var primary = NovaPoshtaText.Normalize(rawQuery);
        if (primary.Length == 0)
        {
            return (string.Empty, []);
        }

        var variants = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { primary };

        void TryAdd(string? candidate)
        {
            if (variants.Count >= 8 || string.IsNullOrWhiteSpace(candidate))
            {
                return;
            }

            var norm = NovaPoshtaText.Normalize(candidate);
            if (norm.Length >= 2 && seen.Add(norm))
            {
                variants.Add(norm);
            }
        }

        var folded = SearchTextNormalizer.Normalize(rawQuery);
        TryAdd(folded);

        AddSettlementAliases(primary, TryAdd);
        if (!string.Equals(folded, primary, StringComparison.Ordinal))
        {
            AddSettlementAliases(folded, TryAdd);
        }

        foreach (var flipped in SearchKeyboardLayout.FlipQueryVariants(rawQuery ?? string.Empty))
        {
            TryAdd(flipped);
            AddSettlementAliases(NovaPoshtaText.Normalize(flipped), TryAdd);
        }

        foreach (var translit in SearchTransliterator.CrossScriptVariants(primary))
        {
            TryAdd(translit);
            AddSettlementAliases(NovaPoshtaText.Normalize(translit), TryAdd);
        }

        return (primary, variants.ToArray());
    }

    public static int? ExtractWarehouseNumber(string? rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return null;
        }

        var cleaned = rawQuery.Replace('№', ' ').Replace('#', ' ');
        var parts = cleaned.Split([' ', ',', ';', ':', '/', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        int? found = null;
        foreach (var part in parts)
        {
            var trimmed = part.Trim('.', '-');
            if (trimmed.Length is >= 1 and <= 6
                && trimmed.All(char.IsAsciiDigit)
                && int.TryParse(trimmed, out var number)
                && number > 0)
            {
                if (found is not null)
                {
                    // Multiple distinct numbers (e.g. "відділення 12 буд 72") -> first number is typically branch number
                    return found;
                }

                found = number;
            }
        }

        return found;
    }

    public static IReadOnlyList<(string Token, string[] Variants, int? ExactNumber)> ExpandWarehouseTokens(string? rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return [];
        }

        var cleaned = rawQuery.Replace('№', ' ').Replace('#', ' ');
        var rawParts = cleaned.Split([' ', '\t', ',', ';', ':', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        var result = new List<(string Token, string[] Variants, int? ExactNumber)>();
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawPart in rawParts)
        {
            var token = NovaPoshtaText.Normalize(rawPart.Trim('.', '-'));
            if (token.Length == 0 || !seenTokens.Add(token))
            {
                continue;
            }

            // Skip standalone filler symbols
            if (!token.Any(char.IsLetterOrDigit))
            {
                continue;
            }

            int? num = token.Length <= 6 && token.All(char.IsAsciiDigit) && int.TryParse(token, out var parsed) && parsed > 0
                ? parsed
                : null;

            var variants = new List<string> { token };
            var seenVar = new HashSet<string>(StringComparer.Ordinal) { token };

            void AddVar(string? candidate)
            {
                if (variants.Count >= 6 || string.IsNullOrWhiteSpace(candidate))
                {
                    return;
                }

                var norm = NovaPoshtaText.Normalize(candidate);
                if (norm.Length > 0 && seenVar.Add(norm))
                {
                    variants.Add(norm);
                }
            }

            var folded = SearchTextNormalizer.Normalize(rawPart.Trim('.', '-'));
            AddVar(folded);

            if (WarehouseKeywordAliases.TryGetValue(token, out var kw))
            {
                AddVar(kw);
            }
            else if (WarehouseKeywordAliases.TryGetValue(folded, out var foldedKw))
            {
                AddVar(foldedKw);
            }
            else
            {
                foreach (var (alias, uk) in WarehouseKeywordAliases)
                {
                    if (token.Length >= 4 && alias.StartsWith(token, StringComparison.Ordinal))
                    {
                        AddVar(uk);
                        break;
                    }
                }
            }

            if (num is null)
            {
                foreach (var flipped in SearchKeyboardLayout.FlipTokenVariants(token))
                {
                    AddVar(flipped);
                }

                foreach (var translit in SearchTransliterator.CrossScriptVariants(token))
                {
                    AddVar(translit);
                }
            }

            result.Add((token, variants.ToArray(), num));
            if (result.Count >= 6)
            {
                break;
            }
        }

        return result;
    }

    public static Expression<Func<T, bool>> OrElse<T>(Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
    {
        var parameter = left.Parameters[0];
        var replaced = new ParameterReplacer(right.Parameters[0], parameter).Visit(right.Body);
        return Expression.Lambda<Func<T, bool>>(Expression.OrElse(left.Body, replaced), parameter);
    }

    private static void AddSettlementAliases(string term, Action<string?> add)
    {
        if (term.Length < 2)
        {
            return;
        }

        foreach (var (alias, uk) in SettlementAliases)
        {
            if (term.StartsWith(alias, StringComparison.Ordinal))
            {
                add(uk + term[alias.Length..]);
                add(uk);
            }
            else if (alias.StartsWith(term, StringComparison.Ordinal) && term.Length >= 3)
            {
                add(uk);
            }
        }
    }

    private sealed class ParameterReplacer(ParameterExpression source, ParameterExpression target) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node == source ? target : base.VisitParameter(node);
    }
}
