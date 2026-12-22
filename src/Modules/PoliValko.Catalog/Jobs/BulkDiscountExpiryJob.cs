using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PoliValko.Catalog.Features.Console.Promotions;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Jobs;

internal sealed class BulkDiscountExpiryJob(
    IServiceScopeFactory scopes, TimeProvider time, ILogger<BulkDiscountExpiryJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var expiry = scope.ServiceProvider.GetRequiredService<BulkDiscountExpiry>();
                await expiry.ExpireAsync(KyivTime.Today(time), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Не вдалося завершити акції. Повторна спроба за хвилину.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
