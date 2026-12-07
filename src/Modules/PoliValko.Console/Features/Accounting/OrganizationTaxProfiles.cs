using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Accounting;

public sealed record OrganizationTaxProfile(Guid Id, DateOnly EffectiveFrom, string Country, string LegalForm,
    string TaxRegime, string VatStatus, Guid Revision);
public sealed record SaveOrganizationTaxProfile(DateOnly EffectiveFrom, string Country, string LegalForm,
    string TaxRegime, string VatStatus, Guid? ExpectedRevision);
public sealed record MonthlyCashReviewRow(string Currency, int Accounts, string? Kind, int Operations,
    string Incoming, string Outgoing);

internal static class OrganizationTaxProfiles
{
    internal static void Map(RouteGroupBuilder accounting)
    {
        var group = accounting.MapGroup("/organizations/{orgId:guid}/tax-profiles");
        group.MapGet("", List).WithName("ConsoleOrganizationTaxProfiles").Produces<List<OrganizationTaxProfile>>();
        group.MapGet("/cash-review", CashReview).WithName("ConsoleOrganizationMonthlyCashReview").Produces<List<MonthlyCashReviewRow>>();
        group.MapPut("/{id:guid}", Save).WithName("ConsoleSaveOrganizationTaxProfile")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<OrganizationTaxProfile>();
    }

    private static IQueryable<OrganizationTaxProfile> Rows(PoliValkoDbContext db, Guid orgId) =>
        db.Database.SqlQuery<OrganizationTaxProfile>($"""
            SELECT id,effective_from,country,legal_form,tax_regime,vat_status,revision
            FROM accounting.organization_tax_profiles WHERE org_id={orgId}
            """);

    private static async Task<IResult> List(Guid orgId, DateOnly? asOf, PoliValkoDbContext db, CancellationToken ct)
    {
        if (!await AccountingEntry.Organizations(db).AnyAsync(o => o.Id == orgId.ToString(), ct)) return Results.NotFound();
        var rows = Rows(db, orgId);
        return Results.Ok(asOf is DateOnly day
            ? await rows.Where(r => r.EffectiveFrom <= day).OrderByDescending(r => r.EffectiveFrom).ThenByDescending(r => r.Id).Take(1).ToListAsync(ct)
            : await rows.OrderByDescending(r => r.EffectiveFrom).ThenByDescending(r => r.Id).ToListAsync(ct));
    }

    private static async Task<IResult> CashReview(Guid orgId, DateOnly month, PoliValkoDbContext db, CancellationToken ct)
    {
        if (month.Day != 1 || month == new DateOnly(9999, 12, 1)) return Results.BadRequest();
        if (!await AccountingEntry.Organizations(db).AnyAsync(o => o.Id == orgId.ToString(), ct)) return Results.NotFound();
        var end = month.AddMonths(1);
        var rows = await db.Database.SqlQuery<MonthlyCashReviewRow>($"""
            WITH accounts AS (
                SELECT id,currency FROM accounting.money_accounts WHERE org_id={orgId} AND opening_day<{end}
            ), movements AS (
                SELECT a.currency,t.kind,count(*)::int AS operations,
                       sum(greatest(t.amount,0)) AS incoming,sum(greatest(-t.amount,0)) AS outgoing
                FROM accounts a JOIN accounting.money_value_dates t ON t.account_id=a.id
                WHERE t.value_day>={month} AND t.value_day<{end}
                GROUP BY a.currency,t.kind
            )
            SELECT c.currency,c.accounts,m.kind,coalesce(m.operations,0) AS operations,
                   coalesce(m.incoming,0)::text AS incoming,coalesce(m.outgoing,0)::text AS outgoing
            FROM (SELECT currency,count(*)::int AS accounts FROM accounts GROUP BY currency) c
            LEFT JOIN movements m ON m.currency=c.currency ORDER BY c.currency,m.kind
            """).ToListAsync(ct);
        return Results.Ok(rows);
    }

    private static async Task<IResult> Save(Guid orgId, Guid id, SaveOrganizationTaxProfile input,
        PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var country = input.Country?.Trim().ToUpperInvariant();
        var form = input.LegalForm?.Trim();
        var regime = input.TaxRegime?.Trim();
        if (id == Guid.Empty || input.EffectiveFrom == default || country is not { Length: 2 } ||
            !country.All(char.IsAsciiLetterUpper) || form is not { Length: > 0 and <= 120 } ||
            regime is not { Length: > 0 and <= 160 } || input.VatStatus is not ("registered" or "unregistered" or "unknown"))
            return Results.BadRequest(new { title = "Перевірте дату, дволітерний код країни, форму, систему оподаткування і статус ПДВ." });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var org = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM accounting.references WHERE id={orgId} AND kind='organization' FOR NO KEY UPDATE
            """).ToListAsync(ct);
        if (org.Count == 0) return Results.NotFound();
        var rows = Rows(db, orgId);
        var before = await rows.SingleOrDefaultAsync(r => r.Id == id, ct);
        var profile = new OrganizationTaxProfile(id, input.EffectiveFrom, country, form, regime, input.VatStatus, Guid.NewGuid());
        if (before is not null && (profile with { Revision = before.Revision }) == before) return Results.Ok(before);
        if (before?.Revision != input.ExpectedRevision)
            return Results.Conflict(new { title = "Профіль змінився. Перечитайте історію перед виправленням." });
        if (await rows.AnyAsync(r => r.Id != id && r.EffectiveFrom == input.EffectiveFrom, ct))
            return Results.Conflict(new { title = "Профіль на цю дату вже є. Відкрийте його для виправлення." });
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.organization_tax_profiles(org_id,id,effective_from,country,legal_form,tax_regime,vat_status,revision)
            VALUES({orgId},{id},{profile.EffectiveFrom},{country},{form},{regime},{profile.VatStatus},{profile.Revision})
            ON CONFLICT (org_id,id) DO UPDATE SET effective_from=EXCLUDED.effective_from,country=EXCLUDED.country,
                legal_form=EXCLUDED.legal_form,tax_regime=EXCLUDED.tax_regime,vat_status=EXCLUDED.vat_status,revision=EXCLUDED.revision
            """, ct);
        audit.Record("accounting.tax_profile_saved", "OrganizationTaxProfile", id.ToString(), new { orgId, before, after = profile });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(profile);
    }
}
