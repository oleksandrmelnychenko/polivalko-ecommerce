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

        return BestPrefixDistance(a, b, limit, lenB);
    }

    // Only three rows are needed for adjacent transpositions. The final row
    // contains the distances to every prefix, so evaluate all lengths at once.
    private static int BestPrefixDistance(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int limit, int minPrefix)
    {
        var cols = b.Length + 1;
        Span<int> rows = cols <= 256 ? stackalloc int[3 * cols] : new int[3 * cols];
        var previousPrevious = rows[..cols];
        var previous = rows.Slice(cols, cols);
        var current = rows[(2 * cols)..];
        for (var j = 0; j < cols; j++)
        {
            previous[j] = j;
        }

        var band = Math.Min(limit, Math.Max(a.Length, b.Length));
        var outside = band + 1;
        for (var i = 1; i <= a.Length; i++)
        {
            var first = Math.Max(1, i - band);
            var last = Math.Min(b.Length, i + band);
            current[first - 1] = first == 1 ? i : outside;
            if (last < b.Length)
            {
                current[last + 1] = outside;
            }

            var rowMin = outside;
            for (var j = first; j <= last; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var best = Math.Min(Math.Min(previous[j], current[j - 1]) + 1, previous[j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    best = Math.Min(best, previousPrevious[j - 2] + 1);
                }

                current[j] = best;
                rowMin = Math.Min(rowMin, best);
            }

            if (rowMin > band)
            {
                return outside;
            }

            var spare = previousPrevious;
            previousPrevious = previous;
            previous = current;
            current = spare;
        }

        var result = outside;
        for (var j = minPrefix; j < cols; j++)
        {
            result = Math.Min(result, previous[j]);
        }

        return result;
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

        // At least one of the first allowed + 1 characters survives within
        // the first 2 * allowed + 1 positions, including two leading insertions.
        var prefix = candidateToken[..Math.Min(candidateToken.Length, 2 * allowed + 1)];
        if (prefix.IndexOfAny(queryStem[..(allowed + 1)]) < 0)
        {
            return null;
        }

        var minPrefix = Math.Max(MinFuzzyLength, queryStem.Length - allowed);
        var maxPrefix = Math.Min(candidateToken.Length, queryStem.Length + allowed);
        var best = BestPrefixDistance(queryStem, candidateToken[..maxPrefix], allowed, minPrefix);
        return best <= allowed ? best : null;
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
