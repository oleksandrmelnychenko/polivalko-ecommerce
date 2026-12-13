using System.Text;

namespace PoliValko.Infrastructure.Text.Search;

/// <summary>
/// Bidirectional QWERTY &lt;-&gt; Ukrainian ("йцукен") and QWERTY &lt;-&gt; Russian keyboard layout converter.
/// Supports both full-query flips and per-token flips (fixing mixed-script queries like "uhf,ks Fiskars").
/// </summary>
public static class SearchKeyboardLayout
{
    private const string LatinKeys = "qwertyuiop[]asdfghjkl;'zxcvbnm,.`";
    private const string UkrainianKeys = "йцукенгшщзхїфівапролджєячсмитьбю'";
    private const string RussianKeys = "йцукенгшщзхъфывапролджэячсмитьбюё";

    private static readonly Dictionary<char, char> LatinToUk = BuildMap(LatinKeys, UkrainianKeys);
    private static readonly Dictionary<char, char> LatinToRu = BuildMap(LatinKeys, RussianKeys);
    private static readonly Dictionary<char, char> CyrillicToLatin = BuildCyrillicToLatinMap();

    /// <summary>
    /// Returns plausible alternative keyboard-layout interpretations of a full query string.
    /// Safe against punctuation (e.g. "ашілфкі, 20" still flips to "fiskars, 20") while rejecting gibberish
    /// where Cyrillic letters turn into interior punctuation (e.g. "жжж" -&gt; ";;;").
    /// </summary>
    public static IReadOnlyList<string> FlipQueryVariants(string rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return [];
        }

        var lower = rawQuery.Trim().ToLowerInvariant();
        var results = new List<string>(3);
        var seen = new HashSet<string>(StringComparer.Ordinal) { lower };

        var hasLatin = lower.Any(char.IsAsciiLetter);
        var hasCyrillic = lower.Any(SearchTextNormalizer.IsCyrillic);

        if (hasLatin)
        {
            // Keep a correctly typed brand alongside a word such as "uhf,ks"
            // (граблі). Numeric commas are decimal separators, never layout keys.
            if (lower.Contains(',') || lower.Contains(';'))
            {
                var chunks = lower.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                foreach (var keyboard in new[] { LatinToUk, LatinToRu })
                {
                    var candidate = string.Join(' ', chunks.Select(word =>
                        (word.Contains(',') || word.Contains(';')) && word.Any(char.IsAsciiLetter)
                        && !word.Any(char.IsAsciiDigit) && !word.Any(SearchTextNormalizer.IsCyrillic)
                            ? Flip(word, keyboard)
                            : word));
                    TryAddFlip(results, seen, candidate, expectCyrillic: true);
                }
            }

            TryAddFlip(results, seen, Flip(lower, LatinToUk), expectCyrillic: true);
            // Russian layout differs on s->ы, ]->ъ, '->э, `->ё; after normalization ы->и and э/ё->е
            var ruFlip = SearchTextNormalizer.Normalize(Flip(lower, LatinToRu));
            TryAddFlip(results, seen, ruFlip, expectCyrillic: true);
        }

        if (hasCyrillic)
        {
            TryAddFlip(results, seen, Flip(lower, CyrillicToLatin), expectCyrillic: false);
        }

        // Mixed-layout rescue: flip only the tokens of the minority/wrong script while keeping others intact.
        if (hasLatin && hasCyrillic)
        {
            var words = lower.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 1)
            {
                var toUk = string.Join(' ', words.Select(w => w.Any(char.IsAsciiLetter) && !w.Any(SearchTextNormalizer.IsCyrillic) ? Flip(w, LatinToUk) : w));
                TryAddFlip(results, seen, toUk, expectCyrillic: true);

                var toLat = string.Join(' ', words.Select(w => w.Any(SearchTextNormalizer.IsCyrillic) && !w.Any(char.IsAsciiLetter) ? Flip(w, CyrillicToLatin) : w));
                TryAddFlip(results, seen, toLat, expectCyrillic: false);
            }
        }

        return results;
    }

    /// <summary>
    /// Flips a single token to its plausible opposite-layout variants (UK, RU-normalized, or Latin).
    /// </summary>
    public static IReadOnlyList<string> FlipTokenVariants(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length < 2)
        {
            return [];
        }

        var lower = token.ToLowerInvariant();
        var hasLatin = lower.Any(char.IsAsciiLetter);
        var hasCyrillic = lower.Any(SearchTextNormalizer.IsCyrillic);
        var results = new List<string>(2);
        var seen = new HashSet<string>(StringComparer.Ordinal) { lower };

        if (hasLatin && !hasCyrillic)
        {
            TryAddTokenFlip(results, seen, SearchTextNormalizer.Normalize(Flip(lower, LatinToUk)));
            TryAddTokenFlip(results, seen, SearchTextNormalizer.Normalize(Flip(lower, LatinToRu)));
        }
        else if (hasCyrillic && !hasLatin)
        {
            TryAddTokenFlip(results, seen, Flip(lower, CyrillicToLatin));
        }

        return results;
    }

    private static void TryAddFlip(List<string> target, HashSet<string> seen, string candidate, bool expectCyrillic)
    {
        var normalized = SearchTextNormalizer.Normalize(candidate);
        if (normalized.Length == 0 || !seen.Add(normalized))
        {
            return;
        }

        // Check that flipping didn't produce nonsense interior punctuation like ";;;" from "жжж"
        if (!IsPlausibleText(normalized, expectCyrillic))
        {
            return;
        }

        target.Add(normalized);
    }

    private static void TryAddTokenFlip(List<string> target, HashSet<string> seen, string candidate)
    {
        if (candidate.Length == 0 || !seen.Add(candidate))
        {
            return;
        }

        if (candidate.All(c => char.IsLetterOrDigit(c) || c is '\'' or '-' or '/' or '.'))
        {
            target.Add(candidate);
        }
    }

    private static bool IsPlausibleText(string text, bool expectCyrillic)
    {
        var letterCount = 0;
        foreach (var c in text)
        {
            if (char.IsLetter(c))
            {
                letterCount++;
                continue;
            }

            if (char.IsAsciiDigit(c) || char.IsWhiteSpace(c) || c is '-' or '\'' or '/' or '.' or ',' or '"')
            {
                continue;
            }

            // Punctuation like ';', '[', ']' inside a flipped word indicates it wasn't a layout mismatch.
            return false;
        }

        if (letterCount == 0)
        {
            return false;
        }

        return expectCyrillic
            ? text.Any(SearchTextNormalizer.IsCyrillic)
            : text.Any(char.IsAsciiLetter);
    }

    private static string Flip(string text, Dictionary<char, char> map)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            sb.Append(map.TryGetValue(ch, out var mapped) ? mapped : ch);
        }

        return sb.ToString();
    }

    private static Dictionary<char, char> BuildMap(string from, string to)
    {
        var map = new Dictionary<char, char>(from.Length);
        for (var i = 0; i < from.Length && i < to.Length; i++)
        {
            map[from[i]] = to[i];
        }

        return map;
    }

    private static Dictionary<char, char> BuildCyrillicToLatinMap()
    {
        var map = BuildMap(UkrainianKeys, LatinKeys);
        // Russian-only layout keys
        map['ы'] = 's';
        map['э'] = '\'';
        map['ъ'] = ']';
        map['ё'] = '`';
        map['ґ'] = '\\';
        return map;
    }
}
