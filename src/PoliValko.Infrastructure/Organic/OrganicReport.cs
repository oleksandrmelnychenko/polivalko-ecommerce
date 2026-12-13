using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PoliValko.Infrastructure.Settings;

namespace PoliValko.Infrastructure.Organic;

// Only the scheduled worker writes this key. Readers bypass the per-process settings cache.
public sealed record OrganicReport(bool Configured, bool GaEnabled, JsonElement? Search = null,
    JsonElement? Ga = null, JsonElement? Inspection = null, string[]? Failed = null, DateTimeOffset? Attempt = null)
{
    internal static bool Enabled(IConfiguration config) =>
        config["SEO_GOOGLE_ENABLED"] is "1" or "true"
        && config["VERCEL_ENV"] is null or "" or "production";

    internal static string Key(IConfiguration config)
    {
        var id = config["SEO_GA4_PROPERTY_ID"]?.Trim();
        return string.IsNullOrEmpty(id) ? "seo.organic.v1.gsc"
            : id.Length <= 16 && id.All(char.IsAsciiDigit) && id[0] != '0' ? "seo.organic.v1.ga." + id
            : "seo.organic.v1.invalid";
    }

    public static async Task<OrganicReport> ReadAsync(IConfiguration config, ISettingsStore settings, CancellationToken ct)
    {
        if (!Enabled(config)) return new(false, false);
        return await settings.GetAsync<OrganicReport>(Key(config), ct, useCache: false)
            ?? new OrganicReport(true, !string.IsNullOrWhiteSpace(config["SEO_GA4_PROPERTY_ID"]));
    }

    internal JsonElement? Part(string source) => source switch
    {
        "search" => Search,
        "ga" => Ga,
        "inspection" => Inspection,
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    internal bool Current(string source, DateOnly today) =>
        Part(source) is JsonElement data && data.TryGetProperty("updated", out var stamp)
        && stamp.GetString() == today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    internal OrganicReport Update(string source, JsonElement data) => source switch
    {
        "search" => this with { Search = data },
        "ga" => this with { Ga = data },
        "inspection" => this with { Inspection = data },
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };
}
