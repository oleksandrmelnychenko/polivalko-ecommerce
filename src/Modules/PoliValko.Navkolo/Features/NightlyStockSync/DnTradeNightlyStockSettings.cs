using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Web;

namespace PoliValko.Navkolo.Features.NightlyStockSync;

public sealed record DnTradeNightlyStockSettingsDto(
    Guid? Revision,
    bool Enabled,
    int RunHourKyiv,
    bool HasApiKey,
    string StoreId,
    bool ImportNewProducts,
    bool SyncOperations,
    int MinProductsGuard,
    DateTimeOffset? UpdatedAt);

public sealed record SaveDnTradeNightlyStockSettingsRequest(
    Guid? Revision,
    bool Enabled,
    int RunHourKyiv,
    string? ApiKey,
    bool ClearApiKey,
    string StoreId,
    bool ImportNewProducts,
    int? MinProductsGuard,
    bool? SyncOperations = null);

internal sealed record StoredDnTradeNightlyStock(
    Guid Revision,
    bool Enabled,
    int RunHourKyiv,
    string? ProtectedApiKey,
    string StoreId,
    Guid WarehouseOrgId,
    Guid WarehouseStoreId,
    bool ImportNewProducts,
    int MinProductsGuard,
    DateTimeOffset UpdatedAt,
    bool? SyncOperations = null);

internal sealed record ResolvedNightlyStockConfig(
    bool Enabled,
    int RunHourKyiv,
    string ApiKey,
    string StoreId,
    Guid WarehouseOrgId,
    Guid WarehouseStoreId,
    bool ImportNewProducts,
    bool SyncOperations,
    int MinProductsGuard);

internal sealed class DnTradeNightlyStockSettings(
    PoliValkoDbContext db,
    IDataProtectionProvider protection,
    IConfiguration configuration)
{
    internal const string Key = "dntrade.nightly_stock_sync.v1";
    internal const string Purpose = "PoliValko.Navkolo.NightlyStockApiKey.v1";

    internal const string DefaultDnTradeStoreId = "833a605c-fa32-46b6-9735-067239c68634"; // Головний Буча
    internal static readonly Guid DefaultWarehouseOrgId = Guid.Parse("ba738a7f-ed5a-4c5b-a062-8ffbf6fb15d2"); // ФОП Валко Анатолій Борисович
    internal static readonly Guid DefaultWarehouseStoreId = Guid.Parse("f74e71d0-4d56-457e-9a25-998c81bed131"); // Головний Буча
    internal const int DefaultRunHourKyiv = 3;
    internal const int DefaultMinProductsGuard = 4500;

    public async Task<StoredDnTradeNightlyStock?> ReadAsync(CancellationToken ct)
    {
        var json = await db.Set<PlatformSetting>().AsNoTracking()
            .Where(s => s.Key == Key)
            .Select(s => s.Value)
            .SingleOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<StoredDnTradeNightlyStock>(json);
    }

    public async Task<ResolvedNightlyStockConfig> ResolveAsync(CancellationToken ct)
    {
        var stored = await ReadAsync(ct);
        var envKey = configuration["DnTradeNightlySync:ApiKey"]?.Trim() ?? "";

        if (stored is null)
        {
            return new ResolvedNightlyStockConfig(
                Enabled: false,
                RunHourKyiv: DefaultRunHourKyiv,
                ApiKey: envKey,
                StoreId: DefaultDnTradeStoreId,
                WarehouseOrgId: DefaultWarehouseOrgId,
                WarehouseStoreId: DefaultWarehouseStoreId,
                ImportNewProducts: true,
                SyncOperations: true,
                MinProductsGuard: DefaultMinProductsGuard);
        }

        var apiKey = string.IsNullOrWhiteSpace(stored.ProtectedApiKey)
            ? envKey
            : protection.CreateProtector(Purpose).Unprotect(stored.ProtectedApiKey);

        return new ResolvedNightlyStockConfig(
            Enabled: stored.Enabled,
            RunHourKyiv: Math.Clamp(stored.RunHourKyiv, 0, 23),
            ApiKey: apiKey,
            StoreId: string.IsNullOrWhiteSpace(stored.StoreId) ? DefaultDnTradeStoreId : stored.StoreId,
            WarehouseOrgId: stored.WarehouseOrgId == Guid.Empty ? DefaultWarehouseOrgId : stored.WarehouseOrgId,
            WarehouseStoreId: stored.WarehouseStoreId == Guid.Empty ? DefaultWarehouseStoreId : stored.WarehouseStoreId,
            ImportNewProducts: stored.ImportNewProducts,
            SyncOperations: stored.SyncOperations ?? true,
            MinProductsGuard: Math.Clamp(stored.MinProductsGuard, 100, 100_000));
    }

    public bool HasEnvApiKey() => !string.IsNullOrWhiteSpace(configuration["DnTradeNightlySync:ApiKey"]);

    public string Protect(string apiKey) => protection.CreateProtector(Purpose).Protect(apiKey);
}

internal static class DnTradeNightlyStockEndpoints
{
    public static RouteGroupBuilder Map(RouteGroupBuilder console)
    {
        var group = console.MapGroup("/integration/dntrade-nightly-stock")
            .WithTags("Console")
            .ExcludeFromDescription()
            .RequireStaff();

        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });

        group.MapGet(string.Empty, GetAsync)
            .RequirePermission(
                PermissionKeys.IntegrationStatusView,
                PermissionKeys.IntegrationJobsRun,
                PermissionKeys.SettingsNavkoloManage)
            .WithName("ConsoleGetDnTradeNightlyStockSettings")
            .Produces<DnTradeNightlyStockSettingsDto>();

        group.MapPut(string.Empty, SaveAsync)
            .RequirePermission(PermissionKeys.IntegrationJobsRun, PermissionKeys.SettingsNavkoloManage)
            .WithName("ConsoleSaveDnTradeNightlyStockSettings")
            .Produces<DnTradeNightlyStockSettingsDto>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireRateLimiting(RateLimitPolicies.Forms);

        return console;
    }

    private static async Task<IResult> GetAsync(DnTradeNightlyStockSettings settings, CancellationToken ct)
    {
        var stored = await settings.ReadAsync(ct);
        return Results.Ok(ToDto(stored, settings.HasEnvApiKey()));
    }

    private static async Task<IResult> SaveAsync(
        SaveDnTradeNightlyStockSettingsRequest request,
        DnTradeNightlyStockSettings settings,
        PoliValkoDbContext db,
        IAuditLog audit,
        HttpContext http,
        TimeProvider time,
        CancellationToken ct)
    {
        if (request.RunHourKyiv is < 0 or > 23)
            return Invalid("runHourKyiv", "Година запуску має бути від 0 до 23.");

        var storeId = (request.StoreId ?? "").Trim();
        if (!Guid.TryParse(storeId, out var parsedStoreId))
            return Invalid("storeId", "Вкажіть коректний ідентифікатор складу DNTrade.");

        var rawKey = request.ApiKey?.Trim();
        if (rawKey is not null && (rawKey.Length > 2048 || rawKey.Any(char.IsControl)))
            return Invalid("apiKey", "Некоректний формат ключа доступу DNTrade.");

        var guard = request.MinProductsGuard ?? DnTradeNightlyStockSettings.DefaultMinProductsGuard;
        if (guard is < 100 or > 100_000)
            return Invalid("minProductsGuard", "Мінімальний поріг захисту має бути від 100 до 100 000 товарів.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({DnTradeNightlyStockSettings.Key}, 0))", ct);

        var current = await settings.ReadAsync(ct);
        if (current?.Revision != request.Revision)
            return Problems.Create(409, "dntrade.nightly_stock_changed", "Налаштування вже змінено", "Оновіть сторінку й повторіть зміну.");

        string? protectedKey;
        if (request.ClearApiKey)
        {
            protectedKey = null;
        }
        else if (!string.IsNullOrWhiteSpace(rawKey))
        {
            protectedKey = settings.Protect(rawKey);
        }
        else
        {
            protectedKey = current?.ProtectedApiKey;
        }

        if (request.Enabled && string.IsNullOrWhiteSpace(protectedKey) && !settings.HasEnvApiKey())
        {
            return Invalid("apiKey", "Щоб увімкнути нічну синхронізацію, вставте ключ доступу DNTrade.");
        }

        var syncOperations = request.SyncOperations ?? current?.SyncOperations ?? true;
        var now = time.GetUtcNow();
        var next = new StoredDnTradeNightlyStock(
            Revision: Guid.NewGuid(),
            Enabled: request.Enabled,
            RunHourKyiv: request.RunHourKyiv,
            ProtectedApiKey: protectedKey,
            StoreId: parsedStoreId.ToString(),
            WarehouseOrgId: current?.WarehouseOrgId is { } orgId && orgId != Guid.Empty
                ? orgId
                : DnTradeNightlyStockSettings.DefaultWarehouseOrgId,
            WarehouseStoreId: current?.WarehouseStoreId is { } whStoreId && whStoreId != Guid.Empty
                ? whStoreId
                : DnTradeNightlyStockSettings.DefaultWarehouseStoreId,
            ImportNewProducts: request.ImportNewProducts,
            MinProductsGuard: guard,
            UpdatedAt: now,
            SyncOperations: syncOperations);

        var staffName = http.User.StaffName();
        var row = await db.Set<PlatformSetting>().SingleOrDefaultAsync(s => s.Key == DnTradeNightlyStockSettings.Key, ct);
        if (row is null)
        {
            row = new PlatformSetting { Key = DnTradeNightlyStockSettings.Key, Value = "", UpdatedBy = staffName };
            db.Add(row);
        }
        row.Value = JsonSerializer.Serialize(next);
        row.UpdatedAt = now;
        row.UpdatedBy = staffName;

        audit.Record("settings.dntrade_nightly_stock_updated", "PlatformSetting", DnTradeNightlyStockSettings.Key, new
        {
            enabled = next.Enabled,
            runHourKyiv = next.RunHourKyiv,
            storeId = next.StoreId,
            importNewProducts = next.ImportNewProducts,
            syncOperations = next.SyncOperations ?? true,
            minProductsGuard = next.MinProductsGuard,
            hasApiKey = next.ProtectedApiKey is not null,
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Results.Ok(ToDto(next, settings.HasEnvApiKey()));
    }

    private static DnTradeNightlyStockSettingsDto ToDto(StoredDnTradeNightlyStock? stored, bool hasEnvKey) =>
        stored is null
            ? new(null, false, DnTradeNightlyStockSettings.DefaultRunHourKyiv, hasEnvKey,
                DnTradeNightlyStockSettings.DefaultDnTradeStoreId, true, true, DnTradeNightlyStockSettings.DefaultMinProductsGuard, null)
            : new(stored.Revision, stored.Enabled, stored.RunHourKyiv, stored.ProtectedApiKey is not null || hasEnvKey,
                stored.StoreId, stored.ImportNewProducts, stored.SyncOperations ?? true, stored.MinProductsGuard, stored.UpdatedAt);

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
