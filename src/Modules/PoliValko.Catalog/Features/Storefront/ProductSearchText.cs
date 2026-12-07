using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Features.Storefront;

internal static class ProductSearchText
{
    private const int MaxWords = 6;
    private static readonly char[] Apostrophes = ['\'', '’', 'ʼ', '`'];
    private static readonly char[] Edges = ['.', ',', ';', ':', '!', '?', '(', ')', '[', ']', '«', '»', '"', '“', '”'];

    public static IReadOnlyList<string> Words(string term)
    {
        var words = term.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Trim(Edges).ToLowerInvariant())
            .Where(word => word.Length > 1 || (word.Length == 1 && char.IsAsciiDigit(word[0])))
            .Distinct()
            .Take(MaxWords)
            .ToList();
        return words.Count > 0 ? words : [term.Trim().ToLowerInvariant()];
    }

    public static string Stem(string word) => SearchStemmer.Stem(word);

    public static IQueryable<Product> Matching(IQueryable<Product> products, string term, IReadOnlyList<string> words)
    {
        var termLower = term.Trim().ToLowerInvariant();
        foreach (var word in words)
        {
            if (!word.Any(char.IsLetterOrDigit))
            {
                products = products.Where(p => p.Sku.ToLower() == termLower);
                continue;
            }

            var pattern = Like(Stem(word));
            products = SearchTextNormalizer.IsPureLatinToken(word)
                ? products.Where(p => p.Sku.ToLower() == termLower
                    || EF.Functions.ILike(p.Name, pattern, SqlLike.Escape)
                    || (p.DisplayName != null && EF.Functions.ILike(p.DisplayName, pattern, SqlLike.Escape))
                    || (p.Brand != null && EF.Functions.ILike(p.Brand, pattern, SqlLike.Escape))
                    || EF.Functions.ILike(p.Slug, pattern, SqlLike.Escape))
                : products.Where(p => p.Sku.ToLower() == termLower
                    || EF.Functions.ILike(p.Name, pattern, SqlLike.Escape)
                    || (p.DisplayName != null && EF.Functions.ILike(p.DisplayName, pattern, SqlLike.Escape))
                    || (p.Brand != null && EF.Functions.ILike(p.Brand, pattern, SqlLike.Escape)));
        }

        return products;
    }

    private static string Like(string text)
    {
        var escaped = SqlLike.EscapePattern(text);
        foreach (var apostrophe in Apostrophes)
        {
            escaped = escaped.Replace(apostrophe, '_');
        }

        return $"%{escaped}%";
    }
}
