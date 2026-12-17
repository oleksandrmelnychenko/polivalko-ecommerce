using Microsoft.AspNetCore.Http;
using PoliValko.Fiscal.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Pos;

public static partial class PosEndpoints
{
    private static async Task<IResult> GetShiftAsync(HttpContext http, Guid registerId, IFiscalPosService fiscalPos, CancellationToken ct)
    {
        try
        {
            var status = await fiscalPos.GetShiftStatusAsync(registerId, ct);
            return Results.Ok(await http.IsStaffAdminAsync(ct) ? status : status with { CashBalance = null });
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            return ProviderError("Не вдалося отримати стан зміни Checkbox", ex.Message);
        }
    }

    private static async Task<IResult> OpenShiftAsync(
        HttpContext http,
        Guid registerId,
        IFiscalPosService fiscalPos,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        try
        {
            var status = await fiscalPos.OpenShiftAsync(registerId, ct);
            audit.Record("pos.shift_opened", "FiscalRegister", registerId.ToString(), status);
            await db.SaveChangesAsync(ct);
            return Results.Ok(await http.IsStaffAdminAsync(ct) ? status : status with { CashBalance = null });
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            return ProviderError("Не вдалося відкрити зміну Checkbox", ex.Message);
        }
    }

    private static async Task<IResult> CloseShiftAsync(
        HttpContext http,
        Guid registerId,
        IFiscalPosService fiscalPos,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        try
        {
            var status = await fiscalPos.CloseShiftAsync(registerId, ct);
            audit.Record("pos.shift_closed", "FiscalRegister", registerId.ToString(), status);
            await db.SaveChangesAsync(ct);
            return Results.Ok(await http.IsStaffAdminAsync(ct) ? status : status with { CashBalance = null });
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            return ProviderError("Не вдалося закрити зміну Checkbox (Z-звіт)", ex.Message);
        }
    }
}
