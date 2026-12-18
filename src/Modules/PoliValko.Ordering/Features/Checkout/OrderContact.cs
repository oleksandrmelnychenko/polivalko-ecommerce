using System.Text.RegularExpressions;
using PoliValko.SharedKernel;

namespace PoliValko.Ordering.Features.Checkout;

internal static partial class OrderContact
{
    // New forms use family, given[, patronymic]. Keep accepting full names from
    // previous clients, but a single word is not enough to address a shipment.
    internal static bool IsFullName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || name.Any(char.IsControl))
            return false;

        if (name.Contains(','))
        {
            var parts = name.Split(',', StringSplitOptions.TrimEntries);
            return parts.Length is 2 or 3 && parts.All(IsNamePart);
        }

        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 2 && words.All(IsNamePart);
    }

    [GeneratedRegex(@"\A\p{L}[\p{L}\p{M}]*(?:[ '’ʼ‘\x60‐‑-]\p{L}[\p{L}\p{M}]*)*\z", RegexOptions.NonBacktracking)]
    private static partial Regex NamePattern();

    internal static bool IsNamePart(string? part) =>
        part is { Length: >= 2 and <= 50 } && NamePattern().IsMatch(part) && part.Count(char.IsLetter) >= 2;

    internal static bool TryPhone(string? value, out string normalized)
    {
        var text = value?.Trim() ?? "";
        return PhoneNumber.TryNormalizeUa(text, out normalized) && text.IndexOf('+', 1) < 0;
    }
}
