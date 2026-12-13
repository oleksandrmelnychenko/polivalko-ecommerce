using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PoliValko.Infrastructure.Persistence;
using PoliValko.SharedKernel;

namespace PoliValko.Infrastructure.Organic;

internal sealed class OrganicWorker(IServiceScopeFactory scopes, IConfiguration config, TimeProvider time,
    ILogger<OrganicWorker> logger) : BackgroundService
{
    internal static void Register(IServiceCollection services)
    {
        services.AddHttpClient<OrganicSync>((sp, http) =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var url = config["BUSINESS_ANALYTICS_URL"] ?? config["BusinessAnalytics:BaseUrl"];
            var secret = (config["BUSINESS_ANALYTICS_AUTH_SECRET"] ?? config["BusinessAnalytics:AuthSecret"])?.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")
                || string.IsNullOrEmpty(secret)) throw new InvalidOperationException("Missing business analytics binding");
            http.BaseAddress = uri;
            http.DefaultRequestHeaders.Add("X-Internal-Auth", secret);
            http.Timeout = TimeSpan.FromSeconds(150);
            http.MaxResponseContentBufferSize = 10 * 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        });
        services.AddHostedService<OrganicWorker>();
    }

    internal static DateTimeOffset Scheduled(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(6, 0)), KyivTime.Zone);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OrganicReport.Enabled(config)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = time.GetUtcNow();
            var day = KyivTime.DateOf(now);
            var next = Scheduled(day);
            if (now >= next)
            {
                next = Scheduled(day.AddDays(1));
                var done = false;
                try { done = await RunExclusiveAsync(stoppingToken); }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Organic publication unavailable ({ErrorType})", ex.GetType().Name);
                }
                var retry = time.GetUtcNow() + OrganicSync.Retry;
                if (!done && retry < next) next = retry;
            }
            var delay = next - time.GetUtcNow();
            if (delay > TimeSpan.Zero) await Task.Delay(delay, time, stoppingToken);
        }
    }

    private async Task<bool> RunExclusiveAsync(CancellationToken ct)
    {
        // Deployments can temporarily overlap. A session lock avoids double-consuming Google quotas.
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PoliValkoDbContext>();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT pg_try_advisory_lock(hashtextextended('organic-worker-v1', 0))";
            if (await command.ExecuteScalarAsync(ct) is not true) return false;
            try { return await scope.ServiceProvider.GetRequiredService<OrganicSync>().RunAsync(ct); }
            finally
            {
                command.CommandText = "SELECT pg_advisory_unlock(hashtextextended('organic-worker-v1', 0))";
                await command.ExecuteScalarAsync(CancellationToken.None);
            }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
