namespace PoliValko.Infrastructure.Text.Search;

/// <summary>
/// Fast, low-allocation fuzzy string matching: bounded Optimal String Alignment (Damerau-Levenshtein) distance
/// supporting first-letter substitutions/transpositions, plus PostgreSQL pg_trgm-compatible trigram similarity.
/// </summary>
public static class SearchFuzzyMatcher
{
    public const int MinFuzzyLength = 4;

    /// <summary>
    /// Computes bounded Damerau-Levenshtein (OSA) distance where an adjacent transposition counts as 1 edit.
    /// Stops early and returns <c>limit + 1</c> if every cell in a row exceeds <paramref name="limit"/>.
    /// </summary>
    public static int Distance(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int limit = int.MaxValue)
    {
        var lenA = a.Length;
        var lenB = b.Length;
        if (Math.Abs(lenA - lenB) > limit)
        {
            return limit == int.MaxValue ? int.MaxValue : limit + 1;
        }

        if (lenA == 0)
        {
            return lenB;
        }

        if (lenB == 0)
        {
            return lenA;
        }

        var cols = lenB + 1;
        var total = (lenA + 1) * cols;
        var d = total <= 1024 ? stackalloc int[total] : new int[total];

        for (var i = 0; i <= lenA; i++)
        {
            d[i * cols] = i;
        }

        for (var j = 0; j <= lenB; j++)
        {
            d[j] = j;
        }

        for (var i = 1; i <= lenA; i++)
        {
            var rowOffset = i * cols;
            var prevRow = (i - 1) * cols;
            var prevPrevRow = (i - 2) * cols;
            var rowMin = int.MaxValue;

            for (var j = 1; j <= lenB; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var best = Math.Min(
                    Math.Min(d[prevRow + j] + 1, d[rowOffset + j - 1] + 1),
                    d[prevRow + j - 1] + cost);

                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    best = Math.Min(best, d[prevPrevRow + j - 2] + 1);
                }

                d[rowOffset + j] = best;
                if (best < rowMin)
                {
                    rowMin = best;
                }
            }

            if (rowMin > limit)
            {
                return limit == int.MaxValue ? int.MaxValue : limit + 1;
            }
        }

        return d[lenA * cols + lenB];
    }

    /// <summary>Adaptive edit distance budget: 0 for &lt;= 3 chars, 1 for 4..6 chars, 2 for 7+ chars.</summary>
    public static int MaxAllowedEdits(int length) => length switch
    {
        < MinFuzzyLength => 0,
        <= 6 => 1,
        _ => 2,
    };

    /// <summary>
    /// Checks whether <paramref name="queryStem"/> fuzzy-matches <paramref name="candidateToken"/> (or its stem-length prefix),
    /// allowing first-letter typos and adjacent transpositions (e.g. "ескатор" -&gt; "секатор", "тпата" -&gt; "лопата").
    /// Returns the best edit distance (1 or 2), or <c>null</c> if outside threshold.
    /// </summary>
    public static int? TryMatchPrefixOrWhole(ReadOnlySpan<char> queryStem, ReadOnlySpan<char> candidateToken)
    {
        var allowed = MaxAllowedEdits(queryStem.Length);
        if (allowed == 0 || candidateToken.Length < MinFuzzyLength || candidateToken.Length < queryStem.Length - allowed)
        {
            return null;
        }

        // Fast rejection: at least one of the first 2 characters must appear in the first 3 chars of the candidate,
        // OR (when allowed >= 2) share at least one character in the first 3 positions.
        // This handles first-letter substitutions ("тпата" vs "лопата") and swaps ("ескатор" vs "секатор") while staying fast.
        var firstOverlap =
            candidateToken[0] == queryStem[0]
            || (candidateToken.Length > 1 && (candidateToken[1] == queryStem[0] || candidateToken[0] == queryStem[1] || candidateToken[1] == queryStem[1]))
            || (candidateToken.Length > 2 && queryStem.Length > 2 && (candidateToken[2] == queryStem[1] || candidateToken[1] == queryStem[2] || candidateToken[2] == queryStem[2]));
        if (!firstOverlap)
        {
            return null;
        }

        var minPrefix = Math.Max(MinFuzzyLength, queryStem.Length - allowed);
        var maxPrefix = Math.Min(candidateToken.Length, queryStem.Length + allowed);
        int? best = null;
        for (var len = minPrefix; len <= maxPrefix; len++)
        {
            var dist = Distance(queryStem, candidateToken[..len], allowed);
            if (dist <= allowed && (best is null || dist < best.Value))
            {
                best = dist;
                if (dist <= 1)
                {
                    break;
                }
            }
        }

        return best;
    }

    /// <summary>Computes trigram Jaccard similarity (0.0 .. 1.0) matching PostgreSQL pg_trgm semantics.</summary>
    public static double TrigramSimilarity(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
        {
            return 0.0;
        }

        var setA = BuildTrigrams(a);
        var setB = BuildTrigrams(b);
        if (setA.Count == 0 || setB.Count == 0)
        {
            return 0.0;
        }

        var intersection = 0;
        foreach (var tri in setA)
        {
            if (setB.Contains(tri))
            {
                intersection++;
            }
        }

        var union = setA.Count + setB.Count - intersection;
        return union == 0 ? 0.0 : (double)intersection / union;
    }

    private static HashSet<string> BuildTrigrams(string text)
    {
        var padded = $"  {text} ";
        var set = new HashSet<string>(Math.Max(1, padded.Length - 2), StringComparer.Ordinal);
        for (var i = 0; i <= padded.Length - 3; i++)
        {
            set.Add(padded.Substring(i, 3));
        }

        return set;
    }
}
