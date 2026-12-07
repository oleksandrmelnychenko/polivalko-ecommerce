using System.Text;
using PoliValko.SharedKernel;

namespace PoliValko.Infrastructure.Text.Search;

/// <summary>
/// Bidirectional Ukrainian/Russian &lt;-&gt; Latin phonetic transliterator for cross-script matching
/// (e.g. "shlang" &lt;-&gt; "шланг", "dobryvo" &lt;-&gt; "добриво", "хантер" &lt;-&gt; "hunter", "гардена" &lt;-&gt; "gardena").
/// </summary>
public static class SearchTransliterator
{
    private static readonly (string Latin, string Cyrillic)[] Digraphs =
    [
        ("shch", "щ"),
        ("sch", "щ"),
        ("zgh", "зг"),
        ("zh", "ж"),
        ("kh", "х"),
        ("ts", "ц"),
        ("ch", "ч"),
        ("sh", "ш"),
        ("yu", "ю"),
        ("iu", "ю"),
        ("ya", "я"),
        ("ia", "я"),
        ("ye", "є"),
        ("ie", "є"),
        ("yi", "ї"),
        ("ph", "ф"),
        ("ck", "к"),
    ];

    private static readonly Dictionary<char, string> SingleLatinToCyrillicStr = new()
    {
        ['a'] = "а", ['b'] = "б", ['c'] = "к", ['d'] = "д", ['e'] = "е",
        ['f'] = "ф", ['g'] = "г", ['h'] = "г", ['i'] = "і", ['j'] = "й",
        ['k'] = "к", ['l'] = "л", ['m'] = "м", ['n'] = "н", ['o'] = "о",
        ['p'] = "п", ['q'] = "к", ['r'] = "р", ['s'] = "с", ['t'] = "т",
        ['u'] = "у", ['v'] = "в", ['w'] = "в", ['x'] = "кс", ['y'] = "и",
        ['z'] = "з",
    };

    /// <summary>
    /// Converts a Cyrillic token into Latin transliteration variants (KMU-55 slug form + phonetic brand variant
    /// where г-&gt;g, х-&gt;h, ц-&gt;c, і/и-&gt;i so "гардена"-&gt;"gardena", "хантер"-&gt;"hanter", "целфаст"-&gt;"celfast").
    /// </summary>
    public static IReadOnlyList<string> CyrillicToLatinVariants(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || !token.Any(SearchTextNormalizer.IsCyrillic))
        {
            return [];
        }

        var results = new List<string>(2);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        var kmu = Transliteration.ToSlug(token);
        if (kmu.Length >= 2 && seen.Add(kmu))
        {
            results.Add(kmu);
        }

        var phonetic = ToPhoneticLatin(token.ToLowerInvariant());
        if (phonetic.Length >= 2 && seen.Add(phonetic))
        {
            results.Add(phonetic);
        }

        return results;
    }

    /// <summary>
    /// Converts a Latin token into Cyrillic transliteration variants (both Ukrainian 'і'/'г' and phonetic 'и'/'х').
    /// Example: "shlang" -&gt; ["шланг"], "hunter" -&gt; ["гунтер", "хантер"], "fiskars" -&gt; ["фіскарс", "фискарс"].
    /// </summary>
    public static IReadOnlyList<string> LatinToCyrillicVariants(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || !token.Any(char.IsAsciiLetter) || token.Any(SearchTextNormalizer.IsCyrillic))
        {
            return [];
        }

        var lower = token.ToLowerInvariant();
        var results = new List<string>(2);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        var uk = ConvertLatinToCyrillic(lower, hAsKha: false, iAsY: false);
        if (uk.Length >= 2 && seen.Add(uk))
        {
            results.Add(uk);
        }

        // Second variant for foreign brands/RU spelling: h->х, i->и, c before e/i/y -> с/ц
        var alt = ConvertLatinToCyrillic(lower, hAsKha: true, iAsY: true);
        if (alt.Length >= 2 && seen.Add(alt))
        {
            results.Add(alt);
        }

        return results;
    }

    /// <summary>Returns cross-script transliteration variants in whichever direction applies to the token.</summary>
    public static IReadOnlyList<string> CrossScriptVariants(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length < 2)
        {
            return [];
        }

        var hasCyr = token.Any(SearchTextNormalizer.IsCyrillic);
        var hasLat = token.Any(char.IsAsciiLetter);
        if (hasCyr && !hasLat)
        {
            return CyrillicToLatinVariants(token);
        }

        if (hasLat && !hasCyr)
        {
            return LatinToCyrillicVariants(token);
        }

        return [];
    }

    private static string ToPhoneticLatin(string lower)
    {
        var sb = new StringBuilder(lower.Length * 2);
        foreach (var c in lower)
        {
            switch (c)
            {
                case 'а': sb.Append('a'); break;
                case 'б': sb.Append('b'); break;
                case 'в': sb.Append('v'); break;
                case 'г' or 'ґ': sb.Append('g'); break;
                case 'д': sb.Append('d'); break;
                case 'е' or 'є' or 'ё' or 'э': sb.Append('e'); break;
                case 'ж': sb.Append("zh"); break;
                case 'з': sb.Append('z'); break;
                case 'и' or 'і' or 'ї' or 'й' or 'ы': sb.Append('i'); break;
                case 'к': sb.Append('k'); break;
                case 'л': sb.Append('l'); break;
                case 'м': sb.Append('m'); break;
                case 'н': sb.Append('n'); break;
                case 'о': sb.Append('o'); break;
                case 'п': sb.Append('p'); break;
                case 'р': sb.Append('r'); break;
                case 'с': sb.Append('s'); break;
                case 'т': sb.Append('t'); break;
                case 'у' or 'ў': sb.Append('u'); break;
                case 'ф': sb.Append('f'); break;
                case 'х': sb.Append('h'); break;
                case 'ц': sb.Append('c'); break;
                case 'ч': sb.Append("ch"); break;
                case 'ш': sb.Append("sh"); break;
                case 'щ': sb.Append("shch"); break;
                case 'ю': sb.Append("yu"); break;
                case 'я': sb.Append("ya"); break;
                case 'ь' or 'ъ' or '\'': break;
                default:
                    if (char.IsAsciiLetterOrDigit(c))
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        return sb.ToString();
    }

    private static string ConvertLatinToCyrillic(string lower, bool hAsKha, bool iAsY)
    {
        var sb = new StringBuilder(lower.Length);
        var i = 0;
        while (i < lower.Length)
        {
            var matched = false;
            foreach (var (lat, cyr) in Digraphs)
            {
                if (i + lat.Length <= lower.Length && lower.AsSpan(i, lat.Length).SequenceEqual(lat))
                {
                    sb.Append(cyr);
                    i += lat.Length;
                    matched = true;
                    break;
                }
            }

            if (matched)
            {
                continue;
            }

            var c = lower[i];
            if (c == 'h' && hAsKha)
            {
                sb.Append('х');
            }
            else if (c == 'i' && iAsY)
            {
                sb.Append('и');
            }
            else if (c == 'c' && i + 1 < lower.Length && lower[i + 1] is 'e' or 'i' or 'y')
            {
                sb.Append(hAsKha ? 'ц' : 'с');
            }
            else if (SingleLatinToCyrillicStr.TryGetValue(c, out var cyrStr))
            {
                sb.Append(cyrStr);
            }
            else if (char.IsAsciiDigit(c))
            {
                sb.Append(c);
            }

            i++;
        }

        return sb.ToString();
    }
}
