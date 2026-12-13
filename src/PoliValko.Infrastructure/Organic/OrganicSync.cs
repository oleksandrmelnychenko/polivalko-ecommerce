using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using PoliValko.Infrastructure.Settings;
using PoliValko.SharedKernel;

namespace PoliValko.Infrastructure.Organic;

internal sealed class OrganicSync(HttpClient client, ISettingsStore settings, IConfiguration config,
    TimeProvider time, ILogger<OrganicSync> logger)
{
    internal static readonly TimeSpan Retry = TimeSpan.FromHours(3);

    internal async Task<bool> RunAsync(CancellationToken ct)
    {
        var today = KyivTime.Today(time);
        var report = await OrganicReport.ReadAsync(config, settings, ct);
        if (!report.Configured) return true;
        if (report.Failed is { Length: > 0 } && report.Attempt is { } attempt &&
            KyivTime.DateOf(attempt) == today && time.GetUtcNow() - attempt < Retry) return false;

        string[] sources = report.GaEnabled ? ["search", "ga", "inspection"] : ["search", "inspection"];
        var failed = new List<string>();
        var changed = false;
        foreach (var source in sources)
        {
            if (report.Current(source, today)) continue;
            changed = true;
            try
            {
                // Short calls allow independent retries. Inspection returns at most ten new URLs per batch.
                for (var batch = 0; batch < (source == "inspection" ? 10 : 1); batch++)
                {
                    var data = await CollectAsync(source, today, report, ct);
                    report = report.Update(source, data);
                    if (report.Current(source, today)) break;
                    if (source == "inspection")
                        await settings.SaveAsync(OrganicReport.Key(config), report, "organic-worker", ct);
                }
                if (!report.Current(source, today)) failed.Add(source);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Provider payloads and headers must never be written to logs or the staff response.
                logger.LogWarning("Organic report {Source} failed ({ErrorType})", source, ex.GetType().Name);
                failed.Add(source);
            }
        }
        if (changed || report.Failed is { Length: > 0 })
        {
            report = report with { Failed = failed.ToArray(), Attempt = time.GetUtcNow() };
            await settings.SaveAsync(OrganicReport.Key(config), report, "organic-worker", ct);
        }
        return failed.Count == 0;
    }

    private async Task<JsonElement> CollectAsync(string source, DateOnly day, OrganicReport report, CancellationToken ct)
    {
        var request = JsonSerializer.SerializeToUtf8Bytes(new
        {
            source, day,
            property = source == "ga" ? config["SEO_GA4_PROPERTY_ID"]?.Trim() : null,
            previous = source == "inspection" ? report.Inspection : null,
        });
        using var content = new ByteArrayContent(request);
        content.Headers.ContentType = new("application/json");
        using var response = await client.PostAsync("organic/collect", content, ct);
        response.EnsureSuccessStatusCode();
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("pages", out var pages)
            || pages.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        if (source == "inspection")
        {
            if (data.GetProperty("checked").Deserialize<DateOnly>() != day) throw new InvalidDataException();
        }
        else if (data.GetProperty("updated").Deserialize<DateOnly>() != day
                 || data.GetProperty("start").Deserialize<DateOnly>() != day.AddDays(-31)
                 || data.GetProperty("end").Deserialize<DateOnly>() != day.AddDays(-4))
            throw new InvalidDataException();
        return data;
    }
}
