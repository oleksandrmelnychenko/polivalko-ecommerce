using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Web;

namespace PoliValko.Console.Features.Settings;

public sealed record PosTerminalDto(
    Guid Id,
    Guid? OrgId,
    string? Organization,
    string Label,
    string? Model,
    string Driver,
    string Transport,
    string Host,
    int Port,
    string? DeviceId,
    string? MerchantId,
    string? BridgeUrl,
    int TimeoutSeconds,
    bool AutoSendOnCard,
    bool Enabled,
    DateTimeOffset UpdatedAt);

public sealed record PosTerminalsDto(
    Guid? Revision,
    List<PosTerminalDto> Terminals);

public sealed record SavePosTerminalRequest(
    Guid? Revision,
    Guid? OrgId,
    string Label,
    string? Model,
    string Driver,
    string Transport,
    string Host,
    int Port,
    string? DeviceId,
    string? MerchantId,
    string? BridgeUrl,
    int? TimeoutSeconds,
    bool AutoSendOnCard,
    bool Enabled);

internal sealed record StoredPosTerminal(
    Guid Id,
    Guid? OrgId,
    string Label,
    string? Model,
    string Driver,
    string Transport,
    string Host,
    int Port,
    string? DeviceId,
    string? MerchantId,
    string? BridgeUrl,
    int TimeoutSeconds,
    bool AutoSendOnCard,
    bool Enabled,
    DateTimeOffset UpdatedAt);

internal sealed record StoredPosTerminals(
    Guid Revision,
    List<StoredPosTerminal> Terminals);

internal sealed record TerminalOrgTitleRow(Guid Id, string Title);

internal static class PosTerminalsEndpoints
{
    internal const string Key = "pos.terminals.v1";
    internal const string DefaultBridgeUrl = "http://127.0.0.1:17440";

    private static readonly HashSet<string> AllowedDrivers =
        new(StringComparer.Ordinal) { "paylink", "privatbank_json", "custom_http" };

    private static readonly HashSet<string> AllowedTransports =
        new(StringComparer.Ordinal) { "local_bridge", "direct_http" };

    public static RouteGroupBuilder Map(RouteGroupBuilder console)
    {
        var group = console.MapGroup("/settings/pos/terminals")
            .WithTags("Console")
            .ExcludeFromDescription()
            .RequireStaff();
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });

        group.MapGet(string.Empty, ListAsync)
            .WithName("ConsoleGetPosTerminals")
            .WithSummary("Список налаштованих банківських POS-терміналів із прив’язкою до ФОПів і протоколів (PayLink, ПриватБанк JSON, HTTP-міст).")
            .RequirePermission(
                PermissionKeys.AccountingView,
                PermissionKeys.FiscalRegistersSwitch,
                PermissionKeys.SettingsPaymentsManage)
            .Produces<PosTerminalsDto>();

        group.MapPut("/{id:guid}", SaveAsync)
            .WithName("ConsoleSavePosTerminal")
            .WithSummary("Додати або оновити банківський POS-термінал у конфігураторі обладнання.")
            .RequirePermission(PermissionKeys.SettingsPaymentsManage)
            .Produces<PosTerminalsDto>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireRateLimiting(RateLimitPolicies.Forms);

        group.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("ConsoleDeletePosTerminal")
            .WithSummary("Видалити банківський POS-термінал із конфігуратора.")
            .RequirePermission(PermissionKeys.SettingsPaymentsManage)
            .Produces<PosTerminalsDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireRateLimiting(RateLimitPolicies.Forms);

        return console;
    }

    private static async Task<IResult> ListAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var stored = await ReadStoredAsync(db, ct);
        return Results.Ok(await ToDtoAsync(db, stored?.Revision, stored?.Terminals ?? [], ct));
    }

    private static async Task<IResult> SaveAsync(
        Guid id,
        SavePosTerminalRequest request,
        PoliValkoDbContext db,
        IAuditLog audit,
        HttpContext context,
        TimeProvider time,
        CancellationToken ct)
    {
        if (id == Guid.Empty) return Problem("id", "Некоректний ідентифікатор термінала.");

        var label = request.Label?.Trim() ?? "";
        if (label.Length is 0 or > 80) return Problem("label", "Вкажіть назву термінала (до 80 символів).");

        var model = NormalizeOptional(request.Model, 80);
        if (request.Model is not null && request.Model.Trim().Length > 80)
            return Problem("model", "Назва моделі задовга (до 80 символів).");

        var driver = (request.Driver ?? "").Trim().ToLowerInvariant();
        if (!AllowedDrivers.Contains(driver))
            return Problem("driver", "Оберіть підтримуваний протокол термінала.");

        var transport = (request.Transport ?? "").Trim().ToLowerInvariant();
        if (!AllowedTransports.Contains(transport))
            return Problem("transport", "Оберіть підтримуваний режим підключення термінала.");

        var host = (request.Host ?? "").Trim();
        if (host.Length is 0 or > 120 || !IsValidHost(host))
            return Problem("host", "Вкажіть коректну IP-адресу або мережеву адресу термінала (наприклад, 192.168.31.137).");

        if (request.Port is < 1 or > 65535)
            return Problem("port", "Порт має бути в межах 1–65535.");

        var deviceId = NormalizeOptional(request.DeviceId, 120);
        if (request.DeviceId is not null && request.DeviceId.Trim().Length > 120)
            return Problem("deviceId", "Ідентифікатор термінала (UID) задовгий (до 120 символів).");

        var merchantId = NormalizeOptional(request.MerchantId, 64);
        if (request.MerchantId is not null && request.MerchantId.Trim().Length > 64)
            return Problem("merchantId", "Код торговця (Merchant ID) задовгий (до 64 символів).");

        var bridgeUrl = NormalizeOptional(request.BridgeUrl, 200);
        if (bridgeUrl is not null)
        {
            bridgeUrl = bridgeUrl.TrimEnd('/');
            if (!Uri.TryCreate(bridgeUrl, UriKind.Absolute, out var bridgeUri)
                || (bridgeUri.Scheme != Uri.UriSchemeHttp && bridgeUri.Scheme != Uri.UriSchemeHttps))
            {
                return Problem("bridgeUrl", "Адреса локального моста має починатися з http:// або https://.");
            }
        }

        var timeoutSeconds = request.TimeoutSeconds ?? 90;
        if (timeoutSeconds is < 15 or > 300)
            return Problem("timeoutSeconds", "Час очікування оплати має бути від 15 до 300 секунд.");

        if (request.OrgId is { } orgId)
        {
            var orgExists = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.references WHERE id = {orgId} AND kind = 'organization'
                """).AnyAsync(ct);
            if (!orgExists) return Problem("orgId", "Організацію (ФОП) не знайдено.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({Key}, 0))", ct);

        var stored = await ReadStoredAsync(db, ct);
        if (stored?.Revision != request.Revision) return Conflict();

        var terminals = (stored?.Terminals ?? []).ToList();
        var now = time.GetUtcNow();
        var updated = new StoredPosTerminal(
            id,
            request.OrgId,
            label,
            model,
            driver,
            transport,
            host,
            request.Port,
            deviceId,
            merchantId,
            bridgeUrl,
            timeoutSeconds,
            request.AutoSendOnCard,
            request.Enabled,
            now);

        var idx = terminals.FindIndex(t => t.Id == id);
        if (idx >= 0) terminals[idx] = updated;
        else terminals.Add(updated);

        var nextRev = Guid.NewGuid();
        var staffName = context.User.StaffName();
        await SaveStoredAsync(db, new StoredPosTerminals(nextRev, terminals), staffName, now, ct);

        audit.Record("settings.pos_terminal_saved", "PosTerminal", id.ToString(), new
        {
            orgId = request.OrgId,
            label,
            model,
            driver,
            transport,
            host,
            port = request.Port,
            deviceId,
            enabled = request.Enabled,
            autoSendOnCard = request.AutoSendOnCard,
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Results.Ok(await ToDtoAsync(db, nextRev, terminals, ct));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id,
        Guid? revision,
        PoliValkoDbContext db,
        IAuditLog audit,
        HttpContext context,
        TimeProvider time,
        CancellationToken ct)
    {
        if (id == Guid.Empty) return Problem("id", "Некоректний ідентифікатор термінала.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({Key}, 0))", ct);

        var stored = await ReadStoredAsync(db, ct);
        if (stored?.Revision != revision) return Conflict();

        var existing = stored?.Terminals ?? [];
        var target = existing.SingleOrDefault(t => t.Id == id);
        if (target is null) return Results.NotFound();

        var terminals = existing.Where(t => t.Id != id).ToList();
        var now = time.GetUtcNow();
        var nextRev = Guid.NewGuid();
        var staffName = context.User.StaffName();
        await SaveStoredAsync(db, new StoredPosTerminals(nextRev, terminals), staffName, now, ct);

        audit.Record("settings.pos_terminal_deleted", "PosTerminal", id.ToString(), new
        {
            label = target.Label,
            orgId = target.OrgId,
            host = target.Host,
            port = target.Port,
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Results.Ok(await ToDtoAsync(db, nextRev, terminals, ct));
    }

    private static async Task<StoredPosTerminals?> ReadStoredAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var json = await db.Set<PlatformSetting>().AsNoTracking()
            .Where(s => s.Key == Key)
            .Select(s => s.Value)
            .SingleOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<StoredPosTerminals>(json);
    }

    private static async Task SaveStoredAsync(
        PoliValkoDbContext db, StoredPosTerminals stored, string staffName, DateTimeOffset now, CancellationToken ct)
    {
        var row = await db.Set<PlatformSetting>().SingleOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null)
        {
            row = new PlatformSetting { Key = Key, Value = "", UpdatedBy = staffName };
            db.Add(row);
        }

        row.Value = JsonSerializer.Serialize(stored);
        row.UpdatedAt = now;
        row.UpdatedBy = staffName;
    }

    private static async Task<PosTerminalsDto> ToDtoAsync(
        PoliValkoDbContext db, Guid? revision, List<StoredPosTerminal> terminals, CancellationToken ct)
    {
        var orgIds = terminals.Where(t => t.OrgId.HasValue).Select(t => t.OrgId!.Value).Distinct().ToArray();
        Dictionary<Guid, string> orgTitles = [];
        if (orgIds.Length > 0)
        {
            var rows = await db.Database.SqlQuery<TerminalOrgTitleRow>($"""
                SELECT id, title
                FROM accounting.references
                WHERE kind = 'organization' AND id = ANY({orgIds})
                """).ToListAsync(ct);
            orgTitles = rows.ToDictionary(r => r.Id, r => r.Title);
        }

        var items = terminals
            .OrderBy(t => t.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Id)
            .Select(t => new PosTerminalDto(
                t.Id,
                t.OrgId,
                t.OrgId is { } oid ? orgTitles.GetValueOrDefault(oid) : null,
                t.Label,
                t.Model,
                t.Driver,
                t.Transport,
                t.Host,
                t.Port,
                t.DeviceId,
                t.MerchantId,
                t.BridgeUrl,
                t.TimeoutSeconds,
                t.AutoSendOnCard,
                t.Enabled,
                t.UpdatedAt))
            .ToList();

        return new PosTerminalsDto(revision, items);
    }

    private static string? NormalizeOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static bool IsValidHost(string host)
    {
        if (host.Contains("://", StringComparison.Ordinal) || host.Contains('/') || host.Contains(' '))
            return false;
        foreach (var ch in host)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or ':'))
                return false;
        }
        return true;
    }

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult Conflict() =>
        Problems.Create(409, "pos.terminals_changed", "Список терміналів уже змінено", "Оновіть сторінку й повторіть зміну.");
}
