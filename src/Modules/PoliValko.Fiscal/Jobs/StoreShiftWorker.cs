using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PoliValko.Fiscal.Contracts;
using PoliValko.Fiscal.Features.Pos;
using PoliValko.Fiscal.Features.Settings;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;
using PoliValko.SharedKernel;

namespace PoliValko.Fiscal.Jobs;

// The API and the daemon have separate logs. Check the binding only, without calling Checkbox.
internal sealed class StoreShiftDiagnostics(IServiceScopeFactory scopes, ILogger<StoreShiftDiagnostics> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var pos = scope.ServiceProvider.GetRequiredService<IFiscalPosService>();
            var all = await pos.ListPosRegistersAsync(stoppingToken);
            var owner = all.Where(r => r.OrgId == StoreShiftWorker.StoreOwner).ToList();
            if (StoreShiftWorker.SelectRegister(all) is not null)
                logger.LogInformation("StoreShift matched one active retail register with credentials");
            else
                logger.LogWarning("StoreShift skipped: owner rows {Count}, site {Site}, active retail {Active}",
                    owner.Count, owner.Count(r => r.IsEcommerce), owner.Count(r => r.Enabled && r.ActiveInPos && !r.IsEcommerce));
        }
        catch (Exception ex)
        {
            logger.LogWarning("StoreShift check failed ({Failure})", ex.GetType().Name);
        }
    }
}

internal sealed class StoreShiftWorker(IServiceScopeFactory scopes, TimeProvider time,
    ILogger<StoreShiftWorker> logger) : BackgroundService
{
    internal static readonly Guid StoreOwner = Guid.Parse("ba738a7f-ed5a-4c5b-a062-8ffbf6fb15d2");
    internal sealed record Progress(DateOnly Day, bool Opened);
    internal enum Operation { None, Close, Open }

    internal static PosRegisterInfo? SelectRegister(IReadOnlyList<PosRegisterInfo> registers)
    {
        var candidates = registers.Where(r => r.OrgId == StoreOwner && r.Enabled && r.ActiveInPos && !r.IsEcommerce)
            .Take(2).ToArray();
        return candidates is [{ HasKeys: true } register] ? register : null;
    }

    internal static Operation Due(DateTimeOffset now, Progress? progress)
    {
        var local = KyivTime.ToLocal(now);
        var today = progress?.Day == KyivTime.DateOf(now);
        if (local.Hour < 2 || local.Hour > 5 || (today && progress!.Opened)) return Operation.None;
        if (local.Hour < 5) return today ? Operation.None : Operation.Close;
        // The 05:00 opening may be retried after a transient failure, never close during trading hours.
        return Operation.Open;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var first = true;
        Progress? last = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = time.GetUtcNow();
            if (first || Due(now, last) != Operation.None)
            {
                try
                {
                    using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    attempt.CancelAfter(TimeSpan.FromSeconds(55));
                    last = await CheckAsync(first, attempt.Token);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    logger.LogError("StoreShift check failed ({Failure}); will recheck Checkbox before retry", ex.GetType().Name);
                }
                first = false;
            }

            var delay = 60000 - time.GetUtcNow().ToUnixTimeMilliseconds() % 60000;
            await Task.Delay(TimeSpan.FromMilliseconds(delay), time, stoppingToken);
        }
    }

    private async Task<Progress?> CheckAsync(bool first, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<PoliValkoDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Coordinate worker replicas and edits to the register's credentials.
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_xact_lock(hashtextextended({FiscalRegistersEndpoints.Key}, 0)) AS "Value"
            """).SingleAsync(ct)) return null;

        var pos = services.GetRequiredService<FiscalPosService>();
        var register = SelectRegister(await pos.ListPosRegistersAsync(ct));
        if (register == null)
        {
            logger.LogWarning("StoreShift skipped: expected one enabled retail register with credentials for the store owner");
            return null;
        }
        if (first) logger.LogInformation("StoreShift matched one retail register, closing 02:00 and opening 05:00 Europe/Kyiv");
        var key = $"fiscal.store-shift.{register.Id:N}";
        var settings = services.GetRequiredService<ISettingsStore>();
        var previous = await settings.GetAsync<Progress>(key, ct, useCache: false);
        var now = time.GetUtcNow();
        var operation = Due(now, previous);
        if (operation == Operation.None) return previous;

        var day = KyivTime.DateOf(now);
        var cutoff = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(2, 0)), KyivTime.Zone);
        var opening = operation == Operation.Open;
        var result = await pos.RunStoreShiftAsync(register.Id, cutoff, opening, ct);
        var progress = new Progress(day, opening);
        services.GetRequiredService<IAuditLog>().Record("pos.shift_scheduled", "FiscalRegister", register.Id.ToString(),
            new { day, operation = operation.ToString(), result.Status, result.ShiftId });
        await settings.SaveAsync(key, progress, "Система", ct);
        await tx.CommitAsync(ct);
        logger.LogInformation("StoreShift {Operation} completed: {Status}", operation, result.Status);
        return progress;
    }
}
