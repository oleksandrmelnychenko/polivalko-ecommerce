namespace PoliValko.Ordering.Features.Shop;

internal static class UkrainianIban
{
    public static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value)
        ? null
        : string.Concat(value.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    public static bool IsValid(string? iban)
    {
        if (iban is not { Length: 29 } || !iban.StartsWith("UA", StringComparison.Ordinal) || iban.AsSpan(2).ContainsAnyExceptInRange('0', '9'))
            return false;

        // Move the country and check digits to the end. U = 30 and A = 10.
        var remainder = 0;
        foreach (var digit in iban.AsSpan(4))
            remainder = (remainder * 10 + digit - '0') % 97;
        remainder = (remainder * 10000 + 3010) % 97;
        var expectedCheck = 98 - remainder * 100 % 97;
        return expectedCheck == (iban[2] - '0') * 10 + iban[3] - '0';
    }
}
