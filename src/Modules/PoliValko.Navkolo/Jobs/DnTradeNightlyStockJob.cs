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
/// Runs the non-destructive DNTrade sync:
/// 1) Nightly full sync (stock + 14-day operations/cashboxes) at the configured Kyiv hour (default 03:00),
/// 2) Silent daytime operations sync (2-day rolling window) every 15 minutes while SyncOperations is enabled,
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
    private static readonly TimeSpan DaytimeOperationsInterval = TimeSpan.FromMinutes(15);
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
                logger.LogError(ex, "Завдання {Job}: збій планувальника синхронізації DNTrade", NavkoloJobs.NightlyStock);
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
            $"INSERT INTO integration.sync_states (job, consecutive_failures) VALUES ({NavkoloJobs.NightlyStock}, 0), ({NavkoloJobs.DaytimeOperations}, 0) ON CONFLICT DO NOTHING",
            ct);

        var requestedNightly = await db.Set<SyncState>().AsNoTracking()
            .AnyAsync(s => s.Job == NavkoloJobs.NightlyStock
                && s.RunRequestedAt != null
                && (s.LastAttemptAt == null || s.RunRequestedAt > s.LastAttemptAt), ct);

        if (requestedNightly)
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
                await RunNightlyJobAsync(services, ScheduledJobService.RequestActor, ct);
            }
            return;
        }

        var requestedDaytime = await db.Set<SyncState>().AsNoTracking()
            .AnyAsync(s => s.Job == NavkoloJobs.DaytimeOperations
                && s.RunRequestedAt != null
                && (s.LastAttemptAt == null || s.RunRequestedAt > s.LastAttemptAt), ct);

        if (requestedDaytime)
        {
            var claimedManualOps = await db.Database.ExecuteSqlAsync($"""
                UPDATE integration.sync_states
                SET last_attempt_at = {now}
                WHERE job = {NavkoloJobs.DaytimeOperations}
                  AND run_requested_at IS NOT NULL
                  AND (last_attempt_at IS NULL OR run_requested_at > last_attempt_at)
                """, ct);

            if (claimedManualOps > 0)
            {
                await RunDaytimeOperationsJobAsync(services, ScheduledJobService.RequestActor, ct);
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
        // On Ukraine spring-forward Sunday (last Sunday of March), 03:00 local time does not exist; shift forward by 1 hour.
        if (kyivTz.IsInvalidTime(scheduledLocal))
        {
            scheduledLocal = scheduledLocal.AddHours(1);
        }
        var scheduledUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(scheduledLocal, kyivTz), TimeSpan.Zero);

        // 1. Nightly full sync once per day at or after configured Kyiv hour.
        if (now >= scheduledUtc)
        {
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

            if (claimedScheduled > 0)
            {
                await RunNightlyJobAsync(services, ScheduledJobService.ScheduleActor, ct);
                return;
            }
        }

        // 2. Silent background daytime operations sync (every 15 min when operations sync is enabled).
        if (!config.SyncOperations)
        {
            return;
        }

        var daytimeCutoff = now - DaytimeOperationsInterval;
        var daytimeRetryCutoff = now - RetryBackoff;
        var claimedDaytime = await db.Database.ExecuteSqlAsync($"""
            UPDATE integration.sync_states
            SET last_attempt_at = {now}
            WHERE job = {NavkoloJobs.DaytimeOperations}
              AND (
                  last_attempt_at IS NULL
                  OR (consecutive_failures = 0 AND last_attempt_at <= {daytimeCutoff})
                  OR (consecutive_failures > 0 AND last_attempt_at <= {daytimeRetryCutoff})
              )
            """, ct);

        if (claimedDaytime > 0)
        {
            await RunDaytimeOperationsJobAsync(services, ScheduledJobService.ScheduleActor, ct);
        }
    }

    private static Task RunNightlyJobAsync(IServiceProvider services, string actor, CancellationToken ct) =>
        services.GetRequiredService<ISyncJournal>().RunAsync(
            NavkoloJobs.NightlyStock,
            actor,
            token => services.GetRequiredService<DnTradeNightlyStockSync>().RunAsync(token),
            ct);

    private static Task RunDaytimeOperationsJobAsync(IServiceProvider services, string actor, CancellationToken ct) =>
        services.GetRequiredService<ISyncJournal>().RunAsync(
            NavkoloJobs.DaytimeOperations,
            actor,
            token => services.GetRequiredService<DnTradeNightlyStockSync>().RunOperationsOnlyAsync(ct: token),
            ct);
}
