using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PoliValko.Fiscal.Configuration;
using PoliValko.Fiscal.Domain;
using PoliValko.Fiscal.Integrations.Checkbox;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;

namespace PoliValko.Fiscal.Features.Settings;

public sealed record FiscalRegisterDto(
    Guid Id,
    Guid? OrgId,
    string? Organization,
    string Label,
    bool IsEcommerce,
    bool ActiveInPos,
    bool Enabled,
    bool HasLicenseKey,
    string? CashierLogin,
    bool HasPassword,
    DateTimeOffset? VerifiedAt,
    string? FiscalNumber);

public sealed record FiscalRegistersDto(
    Guid? Revision,
    List<FiscalRegisterDto> Registers);

public sealed record SaveFiscalRegisterRequest(
    Guid? Revision,
    Guid? OrgId,
    string Label,
    bool IsEcommerce,
    bool ActiveInPos,
    bool Enabled,
    string? LicenseKey,
    string? CashierLogin,
    string? CashierPassword,
    bool ClearKeys);

public sealed record CheckFiscalRegisterRequest(
    Guid? RegisterId,
    string? LicenseKey,
    string? CashierLogin,
    string? CashierPassword);

public sealed record SetActivePosRegistersRequest(
    Guid? Revision,
    List<Guid> ActivePosRegisterIds);

internal sealed record StoredFiscalRegister(
    Guid Id,
    Guid? OrgId,
    string Label,
    bool IsEcommerce,
    bool ActiveInPos,
    bool Enabled,
    string? ProtectedLicenseKey,
    string? CashierLogin,
    string? ProtectedPassword,
    DateTimeOffset? VerifiedAt,
    string? FiscalNumber);

internal sealed record StoredFiscalRegisters(
    Guid Revision,
    List<StoredFiscalRegister> Registers);

internal sealed record OrgTitleRow(Guid Id, string Title);

internal static class FiscalRegistersEndpoints
{
    internal const string Key = "fiscal.registers.v1";
    internal static readonly Guid LegacyPrimaryRegisterId = Guid.Parse("01960000-0000-7000-8000-000000000001");

    public static RouteGroupBuilder Map(RouteGroupBuilder console)
    {
        var group = console.MapGroup("/settings/fiscal/registers").WithTags("Console").RequireStaff();
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });

        group.MapGet(string.Empty, ListAsync)
            .WithName("ConsoleGetFiscalRegisters")
            .WithSummary("Список усіх підключених ПРРО Checkbox по ФОПах, включно з e-commerce та активними на касі (POS).")
            .RequirePermission(PermissionKeys.FiscalRegistersSwitch, PermissionKeys.SettingsPaymentsManage)
            .Produces<FiscalRegistersDto>();

        group.MapPost("/check", CheckAsync)
            .WithName("ConsoleCheckFiscalRegister")
            .WithSummary("Перевірити ключі ПРРО в Checkbox без збереження; порожні поля підставляються зі збереженого ПРРО.")
            .RequirePermission(PermissionKeys.SettingsPaymentsManage)
            .Produces<CheckFiscalDto>()
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .RequireRateLimiting(RateLimitPolicies.Forms);

        group.MapPut("/{id:guid}", SaveAsync)
            .WithName("ConsoleSaveFiscalRegister")
            .WithSummary("Створити або оновити ПРРО Checkbox для ФОПа. Ключі ввімкненого ПРРО перевіряються в Checkbox і шифруються.")
            .RequirePermission(PermissionKeys.SettingsPaymentsManage)
            .Produces<FiscalRegistersDto>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .RequireRateLimiting(RateLimitPolicies.Forms);

        group.MapPut("/active", SetActivePosAsync)
            .WithName("ConsoleSetActivePosFiscalRegisters")
            .WithSummary("Перемкнути активні ПРРО на касі (POS). E-commerce ПРРО залишається активним для сайту.")
            .RequirePermission(PermissionKeys.FiscalRegistersSwitch, PermissionKeys.SettingsPaymentsManage)
            .Produces<FiscalRegistersDto>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireRateLimiting(RateLimitPolicies.Forms);

        group.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("ConsoleDeleteFiscalRegister")
            .WithSummary("Видалити неактивний не-ecommerce ПРРО зі списку.")
            .RequirePermission(PermissionKeys.SettingsPaymentsManage)
            .Produces<FiscalRegistersDto>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireRateLimiting(RateLimitPolicies.Forms);

        return console;
    }

    internal static async Task<StoredFiscalRegisters?> ReadStoredAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var json = await db.Set<PlatformSetting>().AsNoTracking()
            .Where(s => s.Key == Key)
            .Select(s => s.Value)
            .SingleOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<StoredFiscalRegisters>(json);
    }

    internal static async Task<(Guid? Revision, List<StoredFiscalRegister> Registers)> LoadOrBootstrapAsync(
        PoliValkoDbContext db, FiscalGateway gateway, CancellationToken ct)
    {
        var stored = await ReadStoredAsync(db, ct);
        if (stored is not null)
        {
            return (stored.Revision, stored.Registers ?? []);
        }

        var legacy = await gateway.ReadAsync(ct);
        if (legacy is null)
        {
            return (null, []);
        }

        var hasLegacyData = legacy.Enabled
            || !string.IsNullOrWhiteSpace(legacy.ProtectedLicenseKey)
            || !string.IsNullOrWhiteSpace(legacy.CashierLogin)
            || !string.IsNullOrWhiteSpace(legacy.ProtectedPassword);
        if (!hasLegacyData)
        {
            return (null, []);
        }

        var bootstrapped = new StoredFiscalRegister(
            LegacyPrimaryRegisterId,
            OrgId: null,
            Label: "Основна каса",
            IsEcommerce: true,
            ActiveInPos: legacy.Enabled,
            Enabled: legacy.Enabled,
            ProtectedLicenseKey: legacy.ProtectedLicenseKey,
            CashierLogin: legacy.CashierLogin,
            ProtectedPassword: legacy.ProtectedPassword,
            VerifiedAt: legacy.VerifiedAt,
            FiscalNumber: legacy.FiscalNumber);
        return (null, [bootstrapped]);
    }

    internal static async Task SyncLegacyFromEcommerceAsync(
        PoliValkoDbContext db,
        IOptions<FiscalOptions> options,
        StoredFiscalRegister? ecommerce,
        string staffName,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var existingRow = await db.Set<PlatformSetting>().SingleOrDefaultAsync(s => s.Key == FiscalGateway.Key, ct);
        var existing = existingRow is null ? null : JsonSerializer.Deserialize<FiscalGateway.Stored>(existingRow.Value);
        var issueOn = existing?.IssueOn ?? new Dictionary<PaymentMethod, ReceiptMoment>(options.Value.IssueOn);

        var nextLegacy = ecommerce is null
            ? new FiscalGateway.Stored(
                Guid.NewGuid(),
                Enabled: false,
                ProtectedLicenseKey: null,
                CashierLogin: null,
                ProtectedPassword: null,
                IssueOn: issueOn,
                VerifiedAt: null,
                FiscalNumber: null)
            : new FiscalGateway.Stored(
                Guid.NewGuid(),
                Enabled: ecommerce.Enabled && HasKeys(ecommerce),
                ProtectedLicenseKey: ecommerce.ProtectedLicenseKey,
                CashierLogin: ecommerce.CashierLogin,
                ProtectedPassword: ecommerce.ProtectedPassword,
                IssueOn: issueOn,
                VerifiedAt: ecommerce.VerifiedAt,
                FiscalNumber: ecommerce.FiscalNumber);

        if (existingRow is null)
        {
            existingRow = new PlatformSetting { Key = FiscalGateway.Key, Value = "", UpdatedBy = staffName };
            db.Add(existingRow);
        }

        existingRow.Value = JsonSerializer.Serialize(nextLegacy);
        existingRow.UpdatedAt = now;
        existingRow.UpdatedBy = staffName;
    }

    internal static async Task SyncEcommerceFromLegacyAsync(
        PoliValkoDbContext db,
        FiscalGateway.Stored legacy,
        string staffName,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var row = await db.Set<PlatformSetting>().SingleOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) return;
        var stored = JsonSerializer.Deserialize<StoredFiscalRegisters>(row.Value);
        if (stored is null) return;

        var registers = stored.Registers.ToList();
        var index = registers.FindIndex(r => r.IsEcommerce);
        if (index < 0) return;

        var current = registers[index];
        registers[index] = current with
        {
            Enabled = legacy.Enabled,
            ActiveInPos = legacy.Enabled && current.ActiveInPos,
            ProtectedLicenseKey = legacy.ProtectedLicenseKey,
            CashierLogin = legacy.CashierLogin,
            ProtectedPassword = legacy.ProtectedPassword,
            VerifiedAt = legacy.VerifiedAt,
            FiscalNumber = legacy.FiscalNumber,
        };

        row.Value = JsonSerializer.Serialize(new StoredFiscalRegisters(Guid.NewGuid(), registers));
        row.UpdatedAt = now;
        row.UpdatedBy = staffName;
    }

    private static async Task<FiscalRegistersDto> ToDtoAsync(
        PoliValkoDbContext db, Guid? revision, List<StoredFiscalRegister> registers, CancellationToken ct)
    {
        var orgIds = registers.Where(r => r.OrgId.HasValue).Select(r => r.OrgId!.Value).Distinct().ToList();
        var orgTitles = new Dictionary<Guid, string>();
        if (orgIds.Count > 0)
        {
            var rows = await db.Database.SqlQuery<OrgTitleRow>($"""
                SELECT id, title FROM accounting.references WHERE kind = 'organization' AND id = ANY({orgIds})
                """).ToListAsync(ct);
            foreach (var r in rows)
            {
                orgTitles[r.Id] = r.Title;
            }
        }

        var dtos = registers
            .OrderByDescending(r => r.IsEcommerce)
            .ThenBy(r => r.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Id)
            .Select(r => new FiscalRegisterDto(
                r.Id,
                r.OrgId,
                r.OrgId is { } oid && orgTitles.TryGetValue(oid, out var title) ? title : null,
                r.Label,
                r.IsEcommerce,
                r.ActiveInPos && r.Enabled,
                r.Enabled,
                !string.IsNullOrWhiteSpace(r.ProtectedLicenseKey),
                r.CashierLogin,
                !string.IsNullOrWhiteSpace(r.ProtectedPassword),
                r.VerifiedAt,
                r.FiscalNumber))
            .ToList();

        return new FiscalRegistersDto(revision, dtos);
    }

    private static async Task<IResult> ListAsync(PoliValkoDbContext db, FiscalGateway gateway, CancellationToken ct)
    {
        var (revision, registers) = await LoadOrBootstrapAsync(db, gateway, ct);
        return Results.Ok(await ToDtoAsync(db, revision, registers, ct));
    }

    private static async Task<IResult> CheckAsync(
        CheckFiscalRegisterRequest request,
        PoliValkoDbContext db,
        FiscalGateway gateway,
        IHttpClientFactory http,
        IOptions<FiscalOptions> options,
        CancellationToken ct)
    {
        if (InvalidKeys(request.LicenseKey, request.CashierLogin, request.CashierPassword) is { } invalid) return invalid;

        StoredFiscalRegister? existing = null;
        if (request.RegisterId is { } rid && rid != Guid.Empty)
        {
            var (_, registers) = await LoadOrBootstrapAsync(db, gateway, ct);
            existing = registers.SingleOrDefault(r => r.Id == rid);
        }

        var keys = ResolveKeys(request.LicenseKey, request.CashierLogin, request.CashierPassword, existing, gateway);
        if (keys is null)
            return Problem("licenseKey", "Вставте ключ ліцензії каси, логін і пароль касира.");

        try
        {
            var number = await Checkbox(http, options, keys).CheckAsync(ct);
            return Results.Ok(new CheckFiscalDto(number, $"Checkbox прийняв ключі: каса {number}."));
        }
        catch (Exception ex) when (IsConnectionFailure(ex, ct))
        {
            return ConnectionError();
        }
    }

    private static async Task<IResult> SaveAsync(
        Guid id,
        SaveFiscalRegisterRequest request,
        PoliValkoDbContext db,
        FiscalGateway gateway,
        IHttpClientFactory http,
        IOptions<FiscalOptions> options,
        IAuditLog audit,
        HttpContext context,
        TimeProvider time,
        CancellationToken ct)
    {
        if (id == Guid.Empty) return Problem("id", "Некоректний ідентифікатор ПРРО.");
        var label = request.Label?.Trim() ?? "";
        if (label.Length is 0 or > 80) return Problem("label", "Вкажіть коротку назву ПРРО (до 80 символів).");
        if (InvalidKeys(request.LicenseKey, request.CashierLogin, request.CashierPassword) is { } invalid) return invalid;
        if (request.ClearKeys && (request.Enabled || request.ActiveInPos || !Blank(request.LicenseKey) || !Blank(request.CashierPassword)))
            return Problem("licenseKey", "Щоб видалити ключі, вимкніть ПРРО й залиште поля ключів порожніми.");
        if (request.ActiveInPos && !request.Enabled)
            return Problem("activeInPos", "Не можна активувати на касі вимкнений ПРРО.");

        if (request.OrgId is { } orgId)
        {
            var orgExists = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM accounting.references WHERE id = {orgId} AND kind = 'organization'
                """).AnyAsync(ct);
            if (!orgExists) return Problem("orgId", "Організацію (ФОП) не знайдено.");
        }

        var (initialRev, initialRegisters) = await LoadOrBootstrapAsync(db, gateway, ct);
        if (initialRev != request.Revision) return Conflict();

        var stubAvailable = FiscalGateway.Normalize(options.Value.Provider) == FiscalGateway.Stub;
        var existing = initialRegisters.SingleOrDefault(r => r.Id == id);
        var keys = request.ClearKeys ? null : ResolveKeys(request.LicenseKey, request.CashierLogin, request.CashierPassword, existing, gateway);

        DateTimeOffset? verifiedAt = existing?.VerifiedAt;
        string? fiscalNumber = existing?.FiscalNumber;
        if (request.ClearKeys)
        {
            verifiedAt = null;
            fiscalNumber = null;
        }
        else if (request.Enabled)
        {
            if (keys is null)
            {
                var hasAnyKeyInput = !Blank(request.LicenseKey)
                    || !Blank(request.CashierLogin)
                    || !Blank(request.CashierPassword)
                    || !string.IsNullOrWhiteSpace(existing?.ProtectedLicenseKey)
                    || !string.IsNullOrWhiteSpace(existing?.CashierLogin)
                    || !string.IsNullOrWhiteSpace(existing?.ProtectedPassword);

                if (!stubAvailable || hasAnyKeyInput)
                    return Problem("licenseKey", "Вставте ключ ліцензії каси, логін і пароль касира.");
            }
            else
            {
                var keysChanged = existing is null
                    || !existing.Enabled
                    || !Blank(request.LicenseKey)
                    || !Blank(request.CashierLogin)
                    || !Blank(request.CashierPassword)
                    || string.IsNullOrWhiteSpace(existing.FiscalNumber);

                if (keysChanged)
                {
                    try
                    {
                        fiscalNumber = await Checkbox(http, options, keys).CheckAsync(ct);
                        verifiedAt = time.GetUtcNow();
                    }
                    catch (Exception ex) when (IsConnectionFailure(ex, ct))
                    {
                        return ConnectionError();
                    }
                }
            }
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({FiscalGateway.Key}, 0))", ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({Key}, 0))", ct);

        var (lockedRev, lockedRegisters) = await LoadOrBootstrapAsync(db, gateway, ct);
        if (lockedRev != request.Revision) return Conflict();

        var registers = lockedRegisters.ToList();
        var current = registers.SingleOrDefault(r => r.Id == id);

        string? protectedLicense;
        string? login;
        string? protectedPassword;
        if (request.ClearKeys)
        {
            protectedLicense = null;
            login = null;
            protectedPassword = null;
        }
        else
        {
            protectedLicense = Blank(request.LicenseKey) ? current?.ProtectedLicenseKey : gateway.Protect(request.LicenseKey!.Trim());
            login = Blank(request.CashierLogin) ? current?.CashierLogin : request.CashierLogin!.Trim();
            protectedPassword = Blank(request.CashierPassword) ? current?.ProtectedPassword : gateway.Protect(request.CashierPassword!);
        }

        if (request.IsEcommerce)
        {
            for (var i = 0; i < registers.Count; i++)
            {
                if (registers[i].Id != id && registers[i].IsEcommerce)
                {
                    registers[i] = registers[i] with { IsEcommerce = false };
                }
            }
        }

        var updated = new StoredFiscalRegister(
            id,
            request.OrgId,
            label,
            request.IsEcommerce,
            request.Enabled && request.ActiveInPos,
            request.Enabled,
            protectedLicense,
            string.IsNullOrWhiteSpace(login) ? null : login,
            protectedPassword,
            verifiedAt,
            fiscalNumber);

        var idx = registers.FindIndex(r => r.Id == id);
        if (idx >= 0) registers[idx] = updated;
        else registers.Add(updated);

        var now = time.GetUtcNow();
        var staffName = context.User.StaffName();
        var nextRev = Guid.NewGuid();
        await SaveStoredAsync(db, new StoredFiscalRegisters(nextRev, registers), staffName, now, ct);

        var ecommerceReg = registers.SingleOrDefault(r => r.IsEcommerce);
        if (request.IsEcommerce || current?.IsEcommerce == true)
        {
            await SyncLegacyFromEcommerceAsync(db, options, ecommerceReg, staffName, now, ct);
        }

        audit.Record("settings.fiscal_register_saved", "FiscalRegister", id.ToString(), new
        {
            orgId = request.OrgId,
            label,
            isEcommerce = request.IsEcommerce,
            activeInPos = updated.ActiveInPos,
            enabled = updated.Enabled,
            fiscalNumber,
            keysChanged = !Blank(request.LicenseKey) || !Blank(request.CashierLogin) || !Blank(request.CashierPassword) || request.ClearKeys,
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        gateway.Forget();

        return Results.Ok(await ToDtoAsync(db, nextRev, registers, ct));
    }

    private static async Task<IResult> SetActivePosAsync(
        SetActivePosRegistersRequest request,
        PoliValkoDbContext db,
        FiscalGateway gateway,
        IOptions<FiscalOptions> options,
        IAuditLog audit,
        HttpContext context,
        TimeProvider time,
        CancellationToken ct)
    {
        var wanted = (request.ActivePosRegisterIds ?? []).Where(id => id != Guid.Empty).Distinct().ToHashSet();
        var stubAvailable = FiscalGateway.Normalize(options.Value.Provider) == FiscalGateway.Stub;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({Key}, 0))", ct);

        var (lockedRev, lockedRegisters) = await LoadOrBootstrapAsync(db, gateway, ct);
        if (lockedRev != request.Revision) return Conflict();

        var byId = lockedRegisters.ToDictionary(r => r.Id);
        foreach (var id in wanted)
        {
            if (!byId.TryGetValue(id, out var reg))
                return Problem("activePosRegisterIds", "Обраний ПРРО не знайдено.");
            if (!reg.Enabled || (!stubAvailable && !HasKeys(reg)))
                return Problem("activePosRegisterIds", stubAvailable
                    ? $"ПРРО «{reg.Label}» вимкнено. Спершу увімкніть його в налаштуваннях."
                    : $"ПРРО «{reg.Label}» не налаштовано або вимкнено. Спершу підключіть його ключі Checkbox.");
        }

        var registers = lockedRegisters
            .Select(r => r with { ActiveInPos = wanted.Contains(r.Id) })
            .ToList();

        var now = time.GetUtcNow();
        var staffName = context.User.StaffName();
        var nextRev = Guid.NewGuid();
        await SaveStoredAsync(db, new StoredFiscalRegisters(nextRev, registers), staffName, now, ct);

        audit.Record("settings.fiscal_pos_active_updated", "FiscalRegisters", null, new
        {
            activePosRegisterIds = wanted.ToList(),
            activeLabels = registers.Where(r => r.ActiveInPos).Select(r => r.Label).ToList(),
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Results.Ok(await ToDtoAsync(db, nextRev, registers, ct));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id,
        Guid? revision,
        PoliValkoDbContext db,
        FiscalGateway gateway,
        IAuditLog audit,
        HttpContext context,
        TimeProvider time,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({Key}, 0))", ct);

        var (lockedRev, lockedRegisters) = await LoadOrBootstrapAsync(db, gateway, ct);
        if (lockedRev != revision) return Conflict();

        var target = lockedRegisters.SingleOrDefault(r => r.Id == id);
        if (target is null) return Results.NotFound();
        if (target.IsEcommerce && target.Enabled)
            return Problem("id", "Не можна видалити активний ПРРО інтернет-магазину. Спочатку призначте інший ПРРО для сайту або вимкніть його.");

        var registers = lockedRegisters.Where(r => r.Id != id).ToList();
        var now = time.GetUtcNow();
        var staffName = context.User.StaffName();
        var nextRev = Guid.NewGuid();
        await SaveStoredAsync(db, new StoredFiscalRegisters(nextRev, registers), staffName, now, ct);

        audit.Record("settings.fiscal_register_deleted", "FiscalRegister", id.ToString(), new
        {
            label = target.Label,
            orgId = target.OrgId,
            fiscalNumber = target.FiscalNumber,
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Results.Ok(await ToDtoAsync(db, nextRev, registers, ct));
    }

    private static async Task SaveStoredAsync(
        PoliValkoDbContext db, StoredFiscalRegisters stored, string staffName, DateTimeOffset now, CancellationToken ct)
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

    private static CheckboxKeys? ResolveKeys(
        string? license, string? login, string? password, StoredFiscalRegister? existing, FiscalGateway gateway)
    {
        var l = !Blank(license) ? license!.Trim()
            : !string.IsNullOrWhiteSpace(existing?.ProtectedLicenseKey) ? gateway.Unprotect(existing.ProtectedLicenseKey) : null;
        var c = !Blank(login) ? login!.Trim() : existing?.CashierLogin;
        var p = !Blank(password) ? password
            : !string.IsNullOrWhiteSpace(existing?.ProtectedPassword) ? gateway.Unprotect(existing.ProtectedPassword) : null;
        return string.IsNullOrWhiteSpace(l) || string.IsNullOrWhiteSpace(c) || string.IsNullOrEmpty(p)
            ? null
            : new CheckboxKeys(l, c, p);
    }

    private static CheckboxFiscalProvider Checkbox(IHttpClientFactory http, IOptions<FiscalOptions> options, CheckboxKeys keys) =>
        new(http.CreateClient(FiscalSettingsEndpoints.CheckClient), options, new FixedCheckboxCredentials(keys));

    private static IResult? InvalidKeys(string? license, string? login, string? password)
    {
        if (!ValidKey(license)) return Problem("licenseKey", "Некоректний формат ключа ліцензії.");
        if (login is { Length: > 200 }) return Problem("cashierLogin", "Логін касира задовгий.");
        if (password is { Length: > 200 }) return Problem("cashierPassword", "Пароль касира задовгий.");
        return null;
    }

    private static bool HasKeys(StoredFiscalRegister r) =>
        !string.IsNullOrWhiteSpace(r.ProtectedLicenseKey)
        && !string.IsNullOrWhiteSpace(r.CashierLogin)
        && !string.IsNullOrWhiteSpace(r.ProtectedPassword);

    private static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);

    private static bool ValidKey(string? key) => key is null || (key.Trim().Length <= 512 && key.Trim().All(c => c >= '!' && c <= '~'));

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult Conflict() =>
        Problems.Create(409, "fiscal.registers_changed", "Список ПРРО вже змінено", "Оновіть сторінку й повторіть зміну.");

    private static IResult ConnectionError() =>
        Problems.Create(502, "fiscal.connection_failed", "Checkbox не прийняв ключі",
            "Перевірте ключ ліцензії каси, логін і пароль касира в кабінеті Checkbox. Збережені налаштування не змінено.");

    private static bool IsConnectionFailure(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or JsonException or InvalidOperationException or CryptographicException
        || ex is OperationCanceledException && !ct.IsCancellationRequested;
}
