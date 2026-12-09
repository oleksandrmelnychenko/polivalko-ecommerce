using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Sync;
using PoliValko.Navkolo.Contracts;
using PoliValko.Navkolo.Features.NightlyStockSync;

namespace PoliValko.Navkolo.Jobs;

/// <summary>
/// Runs the non-destructive DNTrade stock-only sync once every night at the configured Kyiv hour (default 03:00),
/// plus supports on-demand manual runs from Console -> System -> Integrations.
/// Easily disabled in 1 click when the store finishes migrating off DNTrade.
/// </summary>
internal sealed class DnTradeNightlyStockJob(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<DnTradeNightlyStockJob> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryBackoff = TimeSpan.FromMinutes(30);
    private const int MaxDailyRetries = 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Завдання {Job}: збій планувальника нічної синхронізації DNTrade", NavkoloJobs.NightlyStock);
            }

            await Task.Delay(PollInterval, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<PoliValkoDbContext>();
        var now = time.GetUtcNow();

        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO integration.sync_states (job, consecutive_failures) VALUES ({NavkoloJobs.NightlyStock}, 0) ON CONFLICT DO NOTHING",
            ct);

        var requested = await db.Set<SyncState>().AsNoTracking()
            .AnyAsync(s => s.Job == NavkoloJobs.NightlyStock
                && s.RunRequestedAt != null
                && (s.LastAttemptAt == null || s.RunRequestedAt > s.LastAttemptAt), ct);

        if (requested)
        {
            var claimedManual = await db.Database.ExecuteSqlAsync($"""
                UPDATE integration.sync_states
                SET last_attempt_at = {now}
                WHERE job = {NavkoloJobs.NightlyStock}
                  AND run_requested_at IS NOT NULL
                  AND (last_attempt_at IS NULL OR run_requested_at > last_attempt_at)
                """, ct);

            if (claimedManual > 0)
            {
                await RunJobAsync(services, ScheduledJobService.RequestActor, ct);
            }
            return;
        }

        var config = await services.GetRequiredService<DnTradeNightlyStockSettings>().ResolveAsync(ct);
        if (!config.Enabled || string.IsNullOrWhiteSpace(config.ApiKey))
        {
            return;
        }

        var kyivTz = DnTradeNightlyStockSync.ResolveKyivTimeZone();
        var kyivNow = TimeZoneInfo.ConvertTime(now, kyivTz);
        var scheduledLocal = new DateTime(kyivNow.Year, kyivNow.Month, kyivNow.Day, config.RunHourKyiv, 0, 0, DateTimeKind.Unspecified);
        var scheduledUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(scheduledLocal, kyivTz), TimeSpan.Zero);

        // Wait until today's configured Kyiv night hour (e.g., 03:00 Europe/Kyiv) has been reached.
        if (now < scheduledUtc)
        {
            return;
        }

        var retryCutoff = now - RetryBackoff;
        var claimedScheduled = await db.Database.ExecuteSqlAsync($"""
            UPDATE integration.sync_states
            SET last_attempt_at = {now}
            WHERE job = {NavkoloJobs.NightlyStock}
              AND (last_success_at IS NULL OR last_success_at < {scheduledUtc})
              AND (
                  last_attempt_at IS NULL
                  OR last_attempt_at < {scheduledUtc}
                  OR (consecutive_failures > 0 AND consecutive_failures < {MaxDailyRetries} AND last_attempt_at <= {retryCutoff})
              )
            """, ct);

        if (claimedScheduled == 0)
        {
            return;
        }

        await RunJobAsync(services, ScheduledJobService.ScheduleActor, ct);
    }

    private static Task RunJobAsync(IServiceProvider services, string actor, CancellationToken ct) =>
        services.GetRequiredService<ISyncJournal>().RunAsync(
            NavkoloJobs.NightlyStock,
            actor,
            token => services.GetRequiredService<DnTradeNightlyStockSync>().RunAsync(token),
            ct);
}
