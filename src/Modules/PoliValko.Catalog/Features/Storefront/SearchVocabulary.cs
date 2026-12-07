using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Catalog.Features.Storefront;

/// <summary>Thin facade delegating to the shared <see cref="SearchSynonymDictionary"/> and <see cref="SearchKeyboardLayout"/>.</summary>
internal static class SearchVocabulary
{
    public static IReadOnlySet<string> StopWords => SearchStemmer.StopWords;

    public static IEnumerable<string> Synonyms(string stem) =>
        SearchSynonymDictionary.GetSynonyms(stem);

    public static IEnumerable<string> OtherLayouts(string term) =>
        SearchKeyboardLayout.FlipQueryVariants(term);
}
