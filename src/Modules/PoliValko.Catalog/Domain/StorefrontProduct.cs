namespace PoliValko.Catalog.Domain;

internal static class StorefrontProduct
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
    public static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Kyiv).DateTime);

    // Translated to PostgreSQL, so all catalog projections see the same stock at query time.
    public static decimal BundleStock(Guid parent) => throw new NotSupportedException();

    public static bool ByMetre(string? unit) => unit?.Trim().ToLowerInvariant().TrimEnd('.') is
        "м" or "м.п" or "пог. м" or "пог.м" or "м.пог" or "метр" or "метри" or "метрів" or "m";
}
