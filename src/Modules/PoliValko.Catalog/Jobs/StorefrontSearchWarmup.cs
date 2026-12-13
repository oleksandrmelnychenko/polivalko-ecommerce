using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog.Jobs;

internal sealed class StorefrontSearchWarmup(
    IServiceScopeFactory scopes,
    IHostApplicationLifetime lifetime,
    CatalogSearchIndex index,
    ILogger<StorefrontSearchWarmup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Never hold up the listener or run database work in the startup callback.
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
            await started.Task.WaitAsync(stoppingToken);
            stoppingToken.ThrowIfCancellationRequested();

            var start = Stopwatch.GetTimestamp();
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PoliValkoDbContext>();
            await index.WarmStorefrontAsync(db, stoppingToken);
            logger.LogInformation("Storefront search index ready in {ElapsedMs} ms", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Storefront search warmup failed. The next search can retry on demand.");
        }
    }
}

// Only enabled alongside startup warmup on the storefront API. The delay starts
// after each attempt, so long builds and transient failures never cause catch-up loops.
internal sealed class StorefrontSearchRefresh(
    IServiceScopeFactory scopes,
    CatalogSearchIndex index,
    TimeProvider time,
    ILogger<StorefrontSearchRefresh> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string? pending = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), time, stoppingToken);
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PoliValkoDbContext>();
                pending = await index.RefreshStorefrontAsync(db, pending, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                pending = null;
                logger.LogWarning(ex, "Storefront search refresh failed. A later check or search can retry.");
            }
        }
    }
}
