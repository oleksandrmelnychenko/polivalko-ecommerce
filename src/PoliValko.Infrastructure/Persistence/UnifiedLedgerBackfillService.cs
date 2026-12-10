using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PoliValko.Infrastructure.Persistence;

/// <summary>
/// Completes the historical Unified Accounting Ledger backfill (&gt; 60 days old) in small 90-day
/// transactional slices right after the server starts listening, keeping startup migrations fast (&lt; 3 s).
/// Idempotent and advisory-locked across API and Worker instances; exits immediately once complete.
/// </summary>
internal sealed class UnifiedLedgerBackfillService(
    IServiceScopeFactory scopes,
    ILogger<UnifiedLedgerBackfillService> logger) : BackgroundService
{
    private const string CheckpointKey = "unified_ledger_v1";
    private const string LockKey = "polivalko.unified-ledger-backfill";
    private const int SliceDays = 90;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Yield immediately so HTTP listeners bind before any historical backfill query executes.
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var status = await TryRunNextPhaseAsync(stoppingToken);
                if (status == PhaseStatus.Done)
                {
                    return;
                }

                // Another instance holds the backfill lock or schema is still migrating; retry shortly.
                if (status == PhaseStatus.WaitAndRetry)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "UnifiedLedgerBackfillService: збій фонового дозаповнення історії");
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private enum PhaseStatus { Done, WaitAndRetry }

    private async Task<PhaseStatus> TryRunNextPhaseAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PoliValkoDbContext>();

        var hasTable = await db.Database.SqlQuery<bool>($"""
            SELECT (to_regclass('accounting.ledger_backfill_state') IS NOT NULL) AS "Value"
            """).SingleAsync(ct);

        if (!hasTable)
        {
            return PhaseStatus.WaitAndRetry;
        }

        var isCompleted = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1
                FROM accounting.ledger_backfill_state
                WHERE key = {CheckpointKey}
                  AND completed_at IS NOT NULL
            ) AS "Value"
            """).SingleAsync(ct);

        if (isCompleted)
        {
            return PhaseStatus.Done;
        }

        var bounds = await db.Database.SqlQuery<DateBoundsRow>($"""
            SELECT min(day) AS min_day, max(day) AS max_day
            FROM accounting.documents
            WHERE day IS NOT NULL
            """).SingleAsync(ct);

        if (bounds.MinDay is not { } minDay || bounds.MaxDay is not { } maxDay)
        {
            await FinalizeAsync(db, ct);
            return PhaseStatus.Done;
        }

        // Walk backward in 90-day slices from maxDay + 1 down to minDay so the most recent quarters fill first.
        var cursorTo = maxDay.AddDays(1);
        var totalInserted = 0;

        while (cursorTo > minDay && !ct.IsCancellationRequested)
        {
            var sliceFrom = cursorTo.AddDays(-SliceDays);
            if (sliceFrom < minDay)
            {
                sliceFrom = minDay;
            }

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var locked = await db.Database.SqlQuery<bool>(
                $"SELECT pg_try_advisory_xact_lock(hashtextextended({LockKey}, 0)) AS \"Value\"").SingleAsync(ct);
            if (!locked)
            {
                await tx.RollbackAsync(ct);
                return PhaseStatus.WaitAndRetry;
            }

            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(3));
            var inserted = await db.Database.SqlQuery<int>(
                $"SELECT accounting.backfill_unified_ledger_slice({sliceFrom}, {cursorTo}) AS \"Value\"").SingleAsync(ct);
            await tx.CommitAsync(ct);

            totalInserted += inserted;
            cursorTo = sliceFrom;
        }

        if (ct.IsCancellationRequested)
        {
            return PhaseStatus.WaitAndRetry;
        }

        var finalized = await FinalizeAsync(db, ct);
        if (!finalized)
        {
            return PhaseStatus.WaitAndRetry;
        }

        logger.LogInformation("UnifiedLedgerBackfillService: історичне дозаповнення завершено (+{Count} документів).", totalInserted);
        return PhaseStatus.Done;
    }

    private static async Task<bool> FinalizeAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var locked = await db.Database.SqlQuery<bool>(
            $"SELECT pg_try_advisory_xact_lock(hashtextextended({LockKey}, 0)) AS \"Value\"").SingleAsync(ct);
        if (!locked)
        {
            await tx.RollbackAsync(ct);
            return false;
        }

        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(3));
        await db.Database.ExecuteSqlAsync($"SELECT accounting.finalize_unified_ledger_backfill()", ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private sealed record DateBoundsRow(DateOnly? MinDay, DateOnly? MaxDay);
}
