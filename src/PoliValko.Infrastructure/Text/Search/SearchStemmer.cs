namespace PoliValko.Infrastructure.Text.Search;

/// <summary>
/// Unified Ukrainian + Russian inflectional suffix stemmer, stop-word set, and head-noun boundary prepositions.
/// </summary>
public static class SearchStemmer
{
    public const int MinStemLength = 4;

    /// <summary>
    /// Stop-words that carry little standalone product identity. In analytical search they are treated as
    /// optional tie-break boosters rather than hard exclusions (e.g. "добриво для газону" still finds "Добриво газонне").
    /// </summary>
    public static readonly IReadOnlySet<string> StopWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "для", "на", "з", "із", "зі", "і", "й", "та", "в", "у", "до", "по", "під", "від", "без", "або", "чи",
        "що", "як", "при", "про", "над", "між", "через", "це", "цей", "ця", "ці",
        "и", "с", "со", "от", "к", "из", "или", "под", "при", "про", "над", "между", "через",
        "the", "and", "for", "with", "of", "to", "in", "on", "by", "from", "or",
    };

    /// <summary>Words after which a product title describes purpose/compatibility rather than the subject itself.</summary>
    public static readonly IReadOnlySet<string> HeadBoundaryWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "для", "на", "до", "від", "під", "з", "із", "зі", "в", "у", "без", "от", "под", "к", "с", "for", "with",
    };

    // Ordered longest-first so compound endings strip cleanly before 1-letter endings.
    private static readonly string[] Endings =
    [
        // 3-char Ukrainian & Russian endings
        "ами", "ями", "ові", "еві", "єві", "ого", "его", "ому", "ему", "ими", "іми",
        // 2-char Ukrainian & Russian endings
        "ах", "ях", "ам", "ям", "ів", "їв", "ов", "ев", "ей", "ом", "ем", "єм", "ою", "ею", "єю",
        "ий", "ій", "ая", "яя", "ое", "ее", "ие", "іе", "ої", "еї", "их", "іх", "им", "ім",
        "ую", "юю", "ия", "ія", "ии", "ії", "ию", "ію",
        // 1-char endings
        "а", "я", "о", "е", "є", "и", "і", "ї", "у", "ю", "ь", "й",
    ];

    /// <summary>
    /// Strips common Ukrainian/Russian inflectional suffixes while preserving at least <see cref="MinStemLength"/>
    /// root characters. Leaves Latin, numeric, and mixed tokens untouched.
    /// </summary>
    public static string Stem(string word)
    {
        if (string.IsNullOrEmpty(word) || word.Length <= MinStemLength)
        {
            return word;
        }

        foreach (var c in word)
        {
            if (!SearchTextNormalizer.IsCyrillic(c) && c != '\'')
            {
                return word;
            }
        }

        foreach (var ending in Endings)
        {
            if (word.Length - ending.Length >= MinStemLength && word.EndsWith(ending, StringComparison.Ordinal))
            {
                return word[..^ending.Length];
            }
        }

        return word;
    }
}
