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

namespace PoliValko.Ordering.Features.Shop;

public sealed record BankTransferDetailsDto(
    string RecipientName,
    string? TaxId,
    string Iban,
    string? BankName,
    string Purpose);

public sealed record BankTransferSettingsDto(
    bool Enabled,
    string? RecipientName,
    string? TaxId,
    string? Iban,
    string? BankName,
    string? PurposeTemplate);

public sealed record SaveBankTransferSettingsRequest(
    bool Enabled,
    string? RecipientName,
    string? TaxId,
    string? Iban,
    string? BankName,
    string? PurposeTemplate);

internal static class BankTransferSettingsStore
{
    public const string Key = "payments.bank_transfer.v1";
    public const string DefaultPurposeTemplate = "Оплата замовлення №{number}";

    public static async Task<BankTransferSettingsDto> LoadAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var json = await db.Set<PlatformSetting>()
            .AsNoTracking()
            .Where(s => s.Key == Key)
            .Select(s => s.Value)
            .SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new BankTransferSettingsDto(false, null, null, null, null, DefaultPurposeTemplate);
        }

        var parsed = JsonSerializer.Deserialize<BankTransferSettingsDto>(json);
        return parsed is null
            ? new BankTransferSettingsDto(false, null, null, null, null, DefaultPurposeTemplate)
            : parsed with { PurposeTemplate = string.IsNullOrWhiteSpace(parsed.PurposeTemplate) ? DefaultPurposeTemplate : parsed.PurposeTemplate };
    }

    public static bool IsReady(BankTransferSettingsDto settings) =>
        settings.Enabled
        && !string.IsNullOrWhiteSpace(settings.RecipientName)
        && !string.IsNullOrWhiteSpace(settings.Iban);

    public static BankTransferDetailsDto? BuildDetails(BankTransferSettingsDto settings, string orderNumber)
    {
        if (string.IsNullOrWhiteSpace(settings.RecipientName) || string.IsNullOrWhiteSpace(settings.Iban))
        {
            return null;
        }

        var template = string.IsNullOrWhiteSpace(settings.PurposeTemplate) ? DefaultPurposeTemplate : settings.PurposeTemplate;
        var purpose = template.Contains("{number}", StringComparison.Ordinal)
            ? template.Replace("{number}", orderNumber, StringComparison.Ordinal)
            : $"{template} {orderNumber}";
        return new BankTransferDetailsDto(
            settings.RecipientName.Trim(),
            string.IsNullOrWhiteSpace(settings.TaxId) ? null : settings.TaxId.Trim(),
            settings.Iban.Trim(),
            string.IsNullOrWhiteSpace(settings.BankName) ? null : settings.BankName.Trim(),
            purpose);
    }

    public static RouteGroupBuilder Map(RouteGroupBuilder console)
    {
        var group = console.MapGroup("/settings/payments/bank-transfer")
            .WithTags("Console")
            .RequireStaff(PermissionKeys.SettingsPaymentsManage);
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        group.MapGet(string.Empty, async (PoliValkoDbContext db, CancellationToken ct) =>
                Results.Ok(await LoadAsync(db, ct)))
            .WithName("ConsoleGetBankTransferSettings")
            .Produces<BankTransferSettingsDto>();
        group.MapPut(string.Empty, SaveAsync)
            .WithName("ConsoleSaveBankTransferSettings")
            .Produces<BankTransferSettingsDto>()
            .RequireRateLimiting(RateLimitPolicies.Forms);
        return console;
    }

    private static async Task<IResult> SaveAsync(
        SaveBankTransferSettingsRequest request,
        PoliValkoDbContext db,
        IAuditLog audit,
        HttpContext http,
        TimeProvider time,
        CancellationToken ct)
    {
        var recipient = string.IsNullOrWhiteSpace(request.RecipientName) ? null : request.RecipientName.Trim();
        var taxId = string.IsNullOrWhiteSpace(request.TaxId) ? null : request.TaxId.Trim();
        var iban = string.IsNullOrWhiteSpace(request.Iban) ? null : request.Iban.Trim().Replace(" ", "").ToUpperInvariant();
        var bankName = string.IsNullOrWhiteSpace(request.BankName) ? null : request.BankName.Trim();
        var purpose = string.IsNullOrWhiteSpace(request.PurposeTemplate) ? DefaultPurposeTemplate : request.PurposeTemplate.Trim();

        var errors = new Dictionary<string, string[]>();
        if (recipient is { Length: > 200 }) errors["recipientName"] = ["Не більше 200 символів."];
        if (taxId is { Length: > 30 }) errors["taxId"] = ["Не більше 30 символів."];
        if (iban is { Length: > 40 }) errors["iban"] = ["Не більше 40 символів."];
        if (bankName is { Length: > 200 }) errors["bankName"] = ["Не більше 200 символів."];
        if (purpose.Length > 200) errors["purposeTemplate"] = ["Не більше 200 символів."];
        if (request.Enabled)
        {
            if (string.IsNullOrWhiteSpace(recipient)) errors["recipientName"] = ["Вкажіть отримувача (ФОП / ТОВ)."];
            if (string.IsNullOrWhiteSpace(iban) || iban.Length < 15) errors["iban"] = ["Вкажіть коректний IBAN."];
        }
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        var value = new BankTransferSettingsDto(request.Enabled, recipient, taxId, iban, bankName, purpose);
        var row = await db.Set<PlatformSetting>().SingleOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null)
        {
            row = new PlatformSetting { Key = Key, Value = "", UpdatedBy = http.User.StaffName() };
            db.Add(row);
        }

        row.Value = JsonSerializer.Serialize(value);
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = http.User.StaffName();
        audit.Record("settings.bank_transfer_updated", "BankTransferSettings", null, value);
        await db.SaveChangesAsync(ct);
        return Results.Ok(value);
    }
}
