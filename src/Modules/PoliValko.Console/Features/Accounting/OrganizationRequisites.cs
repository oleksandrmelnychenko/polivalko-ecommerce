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

namespace PoliValko.Console.Features.Accounting;

public sealed record OrganizationRequisitesDto(
    Guid OrgId,
    string Title,
    string? FullName,
    string? TaxId,
    string? Iban,
    string? BankName,
    string? Address,
    string? Phone,
    string? Email,
    string? Signatory,
    string? VatNote);

public sealed record SaveOrganizationRequisitesRequest(
    string? FullName,
    string? TaxId,
    string? Iban,
    string? BankName,
    string? Address,
    string? Phone,
    string? Email,
    string? Signatory,
    string? VatNote);

internal sealed record StoredOrgRequisites(
    string? FullName,
    string? TaxId,
    string? Iban,
    string? BankName,
    string? Address,
    string? Phone,
    string? Email,
    string? Signatory,
    string? VatNote);

internal sealed record OrgRefRow(Guid Id, string Title, string? DefaultIban);

internal static class OrganizationRequisites
{
    internal const string Key = "accounting.organization_requisites.v1";

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/organizations/requisites", ListAsync)
            .WithName("ConsoleGetOrganizationRequisites")
            .Produces<List<OrganizationRequisitesDto>>();

        group.MapPut("/organizations/{orgId:guid}/requisites", SaveAsync)
            .WithName("ConsoleSaveOrganizationRequisites")
            .RequirePermission(PermissionKeys.AccountingOrganizationsManage)
            .Produces<OrganizationRequisitesDto>();
    }

    private static async Task<Dictionary<Guid, StoredOrgRequisites>> ReadMapAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var json = await db.Set<PlatformSetting>().AsNoTracking()
            .Where(s => s.Key == Key)
            .Select(s => s.Value)
            .SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(json)) return [];
        return JsonSerializer.Deserialize<Dictionary<Guid, StoredOrgRequisites>>(json) ?? [];
    }

    private static async Task<IResult> ListAsync(PoliValkoDbContext db, CancellationToken ct)
    {
        var orgs = await db.Database.SqlQuery<OrgRefRow>($"""
            SELECT r.id, r.title,
                   (SELECT a.iban FROM accounting.money_accounts a
                    WHERE a.org_id = r.id AND a.kind = 'bank' AND NOT a.is_archived AND a.iban IS NOT NULL
                    ORDER BY a.opening_day, a.id LIMIT 1) AS default_iban
            FROM accounting.references r
            WHERE r.kind = 'organization'
            ORDER BY r.title, r.id
            """).ToListAsync(ct);

        var map = await ReadMapAsync(db, ct);
        var result = orgs.Select(o =>
        {
            map.TryGetValue(o.Id, out var req);
            return new OrganizationRequisitesDto(
                o.Id,
                o.Title,
                req?.FullName,
                req?.TaxId,
                req?.Iban ?? o.DefaultIban,
                req?.BankName,
                req?.Address,
                req?.Phone,
                req?.Email,
                req?.Signatory,
                req?.VatNote ?? "Без ПДВ");
        }).ToList();

        return Results.Ok(result);
    }

    private static async Task<IResult> SaveAsync(
        Guid orgId,
        SaveOrganizationRequisitesRequest request,
        PoliValkoDbContext db,
        IAuditLog audit,
        HttpContext context,
        TimeProvider time,
        CancellationToken ct)
    {
        var fullName = Clean(request.FullName, 250);
        var taxId = Clean(request.TaxId, 30);
        var iban = Clean(request.Iban, 40)?.Replace(" ", "").ToUpperInvariant();
        var bankName = Clean(request.BankName, 200);
        var address = Clean(request.Address, 300);
        var phone = Clean(request.Phone, 60);
        var email = Clean(request.Email, 160);
        var signatory = Clean(request.Signatory, 160);
        var vatNote = Clean(request.VatNote, 160);

        if (request.FullName?.Trim().Length > 250 || request.TaxId?.Trim().Length > 30 ||
            request.Iban?.Replace(" ", "").Length > 40 || request.BankName?.Trim().Length > 200 ||
            request.Address?.Trim().Length > 300 || request.Phone?.Trim().Length > 60 ||
            request.Email?.Trim().Length > 160 || request.Signatory?.Trim().Length > 160 ||
            request.VatNote?.Trim().Length > 160)
        {
            return Results.BadRequest(new { title = "Перевірте довжину полів реквізитів." });
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({Key}, 0))", ct);

        var org = await db.Database.SqlQuery<OrgRefRow>($"""
            SELECT r.id, r.title, NULL::text AS default_iban
            FROM accounting.references r
            WHERE r.id = {orgId} AND r.kind = 'organization'
            """).SingleOrDefaultAsync(ct);
        if (org is null) return Results.NotFound();

        var map = await ReadMapAsync(db, ct);
        var stored = new StoredOrgRequisites(fullName, taxId, iban, bankName, address, phone, email, signatory, vatNote);
        map[orgId] = stored;

        var now = time.GetUtcNow();
        var staffName = context.User.StaffName();
        var row = await db.Set<PlatformSetting>().SingleOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null)
        {
            row = new PlatformSetting { Key = Key, Value = "", UpdatedBy = staffName };
            db.Add(row);
        }

        row.Value = JsonSerializer.Serialize(map);
        row.UpdatedAt = now;
        row.UpdatedBy = staffName;

        audit.Record("accounting.organization_requisites_saved", "Organization", orgId.ToString(), new
        {
            org.Title,
            fullName,
            taxId,
            iban,
            bankName,
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Results.Ok(new OrganizationRequisitesDto(
            org.Id,
            org.Title,
            fullName,
            taxId,
            iban,
            bankName,
            address,
            phone,
            email,
            signatory,
            vatNote ?? "Без ПДВ"));
    }

    private static string? Clean(string? value, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return null;
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }
}
