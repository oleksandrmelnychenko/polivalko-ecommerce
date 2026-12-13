using System.Globalization;
using System.Text.RegularExpressions;

namespace PoliValko.Infrastructure.Text.Search;

/// <summary>
/// Normalizes physical measurements, fractions, dimensions, and glued/spaced units across UK/RU/EN:
/// e.g. "25мм" &lt;-&gt; "25 мм" &lt;-&gt; "25mm" &lt;-&gt; "25 mm", "0,5 кг" &lt;-&gt; "0.5kg" &lt;-&gt; "500g",
/// "1/2\"" &lt;-&gt; "1/2" &lt;-&gt; "½", "20х25" &lt;-&gt; "20x25".
/// </summary>
public static partial class SearchUnitNormalizer
{
    private static readonly Dictionary<string, string> UnitMap = new(StringComparer.Ordinal)
    {
        // Length
        ["мм"] = "mm", ["mm"] = "mm",
        ["см"] = "cm", ["cm"] = "cm",
        ["м"] = "m", ["m"] = "m", ["метр"] = "m", ["метра"] = "m", ["метри"] = "m", ["метрів"] = "m", ["метров"] = "m",
        // Mass
        ["мг"] = "mg", ["mg"] = "mg",
        ["г"] = "g", ["гр"] = "g", ["g"] = "g", ["gr"] = "g", ["грам"] = "g", ["грама"] = "g", ["грамів"] = "g", ["грамм"] = "g",
        ["кг"] = "kg", ["kg"] = "kg", ["кілограм"] = "kg", ["килограмм"] = "kg",
        // Volume
        ["мл"] = "ml", ["ml"] = "ml",
        ["л"] = "l", ["l"] = "l", ["літр"] = "l", ["літра"] = "l", ["літрів"] = "l", ["литр"] = "l", ["литра"] = "l", ["литров"] = "l",
        // Flow / Pressure / Electrical / Pack
        ["л/год"] = "l/h", ["л/ч"] = "l/h", ["l/h"] = "l/h",
        ["бар"] = "bar", ["bar"] = "bar", ["атм"] = "bar", ["atm"] = "bar",
        ["вт"] = "w", ["w"] = "w", ["ват"] = "w", ["ватт"] = "w",
        ["квт"] = "kw", ["kw"] = "kw",
        ["в"] = "v", ["v"] = "v", ["вольт"] = "v",
        ["аг"] = "ah", ["ah"] = "ah", ["а/год"] = "ah",
        ["шт"] = "pcs", ["pcs"] = "pcs",
        ["дюйм"] = "in", ["дюйма"] = "in", ["дюймів"] = "in", ["дюймов"] = "in", ["inch"] = "in", ["\""] = "in",
    };

    [GeneratedRegex(@"^(?<num>\d+(?:\.\d+)?)(?<unit>мм|см|мг|мл|кг|квт|гр|вт|шт|бар|атм|л/год|л/ч|l/h|mm|cm|mg|ml|kg|kw|gr|pcs|bar|atm|ah|аг|г|л|м|в|g|l|m|w|v|""|дюйм[а-яіїє]*)$")]
    private static partial Regex GluedMeasureRegex();

    [GeneratedRegex(@"^(?<num>\d+/\d+)""?$")]
    private static partial Regex FractionRegex();

    [GeneratedRegex(@"^(?<a1>\d+(?:\.\d+)?)x(?<a2>\d+(?:\.\d+)?)(?:x(?<a3>\d+(?:\.\d+)?))?$")]
    private static partial Regex DimensionRegex();

    [GeneratedRegex(@"^\d+(?:\.\d+)?$")]
    private static partial Regex PureNumberRegex();

    /// <summary>
    /// Scans already-split normalized tokens and emits canonical measurement tokens (and cross-unit equivalents)
    /// while merging adjacent number + unit pairs ("25", "мм" -&gt; "25mm").
    /// </summary>
    public static IReadOnlyList<UnitToken> ExtractMeasureTokens(IReadOnlyList<string> rawTokens)
    {
        var results = new List<UnitToken>(rawTokens.Count);
        for (var i = 0; i < rawTokens.Count; i++)
        {
            var current = rawTokens[i];
            if (string.IsNullOrEmpty(current))
            {
                continue;
            }

            // Case 1: Fraction like "1/2" or "1/2\"" optionally followed by "дюйм*"
            var fracMatch = FractionRegex().Match(current);
            if (fracMatch.Success)
            {
                var frac = fracMatch.Groups["num"].Value;
                var hasInch = current.EndsWith('"');
                if (!hasInch && i + 1 < rawTokens.Count && TryMapUnit(rawTokens[i + 1], out var nextUnit) && nextUnit == "in")
                {
                    hasInch = true;
                    i++;
                }

                results.Add(new UnitToken(
                    Canonical: frac,
                    Aliases: hasInch ? [$"{frac}\"", $"{frac}in"] : [$"{frac}\""],
                    ConsumedNext: false));
                continue;
            }

            // Case 2: Dimension like "20x25" or "20x25x30"
            var dimMatch = DimensionRegex().Match(current);
            if (dimMatch.Success)
            {
                var a1 = NormalizeNumberString(dimMatch.Groups["a1"].Value);
                var a2 = NormalizeNumberString(dimMatch.Groups["a2"].Value);
                var canonical = dimMatch.Groups["a3"].Success
                    ? $"{a1}x{a2}x{NormalizeNumberString(dimMatch.Groups["a3"].Value)}"
                    : $"{a1}x{a2}";
                var aliases = dimMatch.Groups["a3"].Success
                    ? new[] { a1, a2, NormalizeNumberString(dimMatch.Groups["a3"].Value) }
                    : new[] { a1, a2 };
                results.Add(new UnitToken(canonical, aliases, ConsumedNext: false));
                continue;
            }

            // Case 3: Glued number + unit ("25мм", "500ml", "1.5кг", "15м", "1\"")
            var gluedMatch = GluedMeasureRegex().Match(current);
            if (gluedMatch.Success && TryMapUnit(gluedMatch.Groups["unit"].Value, out var gluedUnit))
            {
                var numStr = NormalizeNumberString(gluedMatch.Groups["num"].Value);
                results.Add(BuildNumericMeasure(numStr, gluedUnit, consumedNext: false));
                continue;
            }

            // Case 4: Spaced number + unit ("25" + "мм", "0.5" + "кг", "4" + "л/год")
            if (PureNumberRegex().IsMatch(current) && i + 1 < rawTokens.Count && TryMapUnit(rawTokens[i + 1], out var spacedUnit))
            {
                var numStr = NormalizeNumberString(current);
                results.Add(BuildNumericMeasure(numStr, spacedUnit, consumedNext: true));
                i++;
                continue;
            }

            // Case 5: Plain number ("0.50" -> "0.5")
            if (PureNumberRegex().IsMatch(current))
            {
                var numStr = NormalizeNumberString(current);
                results.Add(new UnitToken(numStr, [], ConsumedNext: false));
                continue;
            }

            // Regular non-unit token
            results.Add(new UnitToken(current, [], ConsumedNext: false));
        }

        return results;
    }

    public static bool TryMapUnit(string token, out string canonicalUnit) =>
        UnitMap.TryGetValue(token.TrimEnd('.'), out canonicalUnit!);

    public static bool IsUnitWord(string token) =>
        UnitMap.ContainsKey(token.TrimEnd('.'));

    private static UnitToken BuildNumericMeasure(string numStr, string unit, bool consumedNext)
    {
        var canonical = $"{numStr}{unit}";
        var aliases = new List<string>(4) { numStr };
        if (unit == "in")
        {
            aliases.Add($"{numStr}\"");
        }

        if (decimal.TryParse(numStr, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) && value > 0m)
        {
            switch (unit)
            {
                case "kg" when value <= decimal.MaxValue / 1000m:
                    aliases.Add($"{FormatDecimal(value * 1000m)}g");
                    break;
                case "g" when value >= 100m:
                    aliases.Add($"{FormatDecimal(value / 1000m)}kg");
                    break;
                case "l" when value <= decimal.MaxValue / 1000m:
                    aliases.Add($"{FormatDecimal(value * 1000m)}ml");
                    break;
                case "ml" when value >= 100m:
                    aliases.Add($"{FormatDecimal(value / 1000m)}l");
                    break;
                case "m" when value <= 20m:
                    aliases.Add($"{FormatDecimal(value * 100m)}cm");
                    break;
                case "cm" when value <= decimal.MaxValue / 10m:
                    aliases.Add($"{FormatDecimal(value / 100m)}m");
                    aliases.Add($"{FormatDecimal(value * 10m)}mm");
                    break;
                case "mm":
                    aliases.Add($"{FormatDecimal(value / 10m)}cm");
                    break;
            }
        }

        return new UnitToken(canonical, aliases, consumedNext);
    }

    private static string NormalizeNumberString(string raw)
    {
        if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var val))
        {
            return FormatDecimal(val);
        }

        return raw;
    }

    private static string FormatDecimal(decimal value) =>
        value.ToString("0.######", CultureInfo.InvariantCulture);

    public sealed record UnitToken(string Canonical, IReadOnlyList<string> Aliases, bool ConsumedNext);
}
