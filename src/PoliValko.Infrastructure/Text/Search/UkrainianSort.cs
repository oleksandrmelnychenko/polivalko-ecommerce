using System.Globalization;

namespace PoliValko.Infrastructure.Text.Search;

/// <summary>
/// Ukrainian locale-aware sorting and natural numeric ordering utilities shared across all backend modules.
/// Ensures consistent Ukrainian alphabet ordering (А, Б, В, Г, Ґ, Д, Е, Є, Ж, З, И, І, Ї, Й, ... Я)
/// and numeric segment ordering ("2 г" &lt; "10 г", "1/2" &lt; "3/4").
/// </summary>
public static class UkrainianSort
{
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("uk-UA");

    /// <summary>Case-insensitive Ukrainian alphabetical comparer.</summary>
    public static readonly StringComparer IgnoreCase = StringComparer.Create(Culture, CompareOptions.IgnoreCase);

    /// <summary>Case-insensitive Ukrainian natural numeric comparer ("2 г" &lt; "10 г").</summary>
    public static readonly StringComparer NaturalIgnoreCase = StringComparer.Create(
        Culture,
        CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    /// <summary>Case-sensitive Ukrainian natural numeric comparer (preserves CategoryQueries.NaturalOrder behavior).</summary>
    public static readonly StringComparer Natural = StringComparer.Create(
        Culture,
        CompareOptions.NumericOrdering);

    public static int Compare(string? a, string? b) =>
        NaturalIgnoreCase.Compare(a ?? string.Empty, b ?? string.Empty);

    public static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static string EffectiveTitle(string? displayName, string fallbackName) =>
        !string.IsNullOrWhiteSpace(displayName) ? displayName.Trim() : fallbackName;
}
