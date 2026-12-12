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
        if (deviceId is not null && !IsValidDeviceId(deviceId))
            return Problem("deviceId", "Ідентифікатор термінала (UID) містить недозволені символи.");

        var merchantId = NormalizeOptional(request.MerchantId, 64);
        if (request.MerchantId is not null && request.MerchantId.Trim().Length > 64)
            return Problem("merchantId", "Код торговця (Merchant ID) задовгий (до 64 символів).");

        var bridgeUrl = NormalizeOptional(request.BridgeUrl, 200);
        if (bridgeUrl is not null)
        {
            bridgeUrl = bridgeUrl.TrimEnd('/');
            if (!IsAllowedBridgeUrl(bridgeUrl))
            {
                return Problem("bridgeUrl", "Адреса локального моста дозволена лише на http://127.0.0.1:<порт> або http://localhost:<порт>.");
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

    private static bool IsAllowedBridgeUrl(string bridgeUrl)
    {
        if (!Uri.TryCreate(bridgeUrl, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return false;
        if (uri.AbsolutePath is not ("/" or ""))
            return false;
        if (uri.Port is < 1 or > 65535)
            return false;
        return string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal)
            || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsValidDeviceId(string deviceId)
    {
        if (deviceId is "." or ".." || deviceId.Contains("..", StringComparison.Ordinal))
            return false;
        foreach (var ch in deviceId)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or ':' or '-'))
                return false;
        }
        return true;
    }

    private static bool IsValidHost(string host)
    {
        var normalized = host.Trim().ToLowerInvariant();
        if (normalized.Length is 0 or > 120)
            return false;
        if (normalized is "localhost" or "::1")
            return true;

        if (normalized.EndsWith(".local", StringComparison.Ordinal))
        {
            var labels = normalized.Split('.');
            if (labels.Length < 2) return false;
            foreach (var label in labels)
            {
                if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-')
                    return false;
                foreach (var ch in label)
                {
                    if (!(char.IsAsciiLetterOrDigit(ch) || ch == '-'))
                        return false;
                }
            }
            return true;
        }

        var parts = normalized.Split('.');
        if (parts.Length != 4)
            return false;
        Span<int> octets = stackalloc int[4];
        for (var i = 0; i < 4; i++)
        {
            var part = parts[i];
            if (part.Length is 0 or > 3 || (part.Length > 1 && part[0] == '0'))
                return false;
            if (!int.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
                || value is < 0 or > 255)
            {
                return false;
            }
            octets[i] = value;
        }

        // Allow only RFC1918 private LAN and loopback; explicitly reject 169.254.0.0/16 and public IPs.
        return octets[0] == 127
            || octets[0] == 10
            || (octets[0] == 192 && octets[1] == 168)
            || (octets[0] == 172 && octets[1] is >= 16 and <= 31);
    }

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult Conflict() =>
        Problems.Create(409, "pos.terminals_changed", "Список терміналів уже змінено", "Оновіть сторінку й повторіть зміну.");
}
