using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Accounting;

public sealed record PartnerCleanupRequest(Guid[] Ids, string Action);
public sealed record PartnerCleanupResult(int Deleted, int Archived, int Restored, int Skipped);

internal static class PartnerCleanup
{
    internal static void Map(RouteGroupBuilder group) =>
        group.MapPost("/partners/cleanup", Apply).WithName("ConsoleAccountingPartnerCleanup")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<PartnerCleanupResult>();

    private static async Task<IResult> Apply(PartnerCleanupRequest input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var ids = (input.Ids ?? []).Distinct().Order().ToArray();
        if (ids.Length is 0 or > 200 || ids.Contains(Guid.Empty) || input.Action is not ("remove" or "archive" or "restore"))
            return Results.Problem(detail: "Оберіть дію та від 1 до 200 контрагентів.", statusCode: 400);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var restore = input.Action == "restore";
        // Serialize with both DNTrade sync paths before locking individual partners.
        if (!restore)
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"navkolo.partners"}, 0))", ct);

        var cards = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM accounting.partners p
            WHERE id=ANY({ids}) AND merged_into IS NULL AND (archived_at IS NOT NULL)={restore}
              AND ({restore} OR lower(trim(title)) <> lower('Кінцевий споживач'))
            ORDER BY id FOR UPDATE
            """).ToArrayAsync(ct);
        var deleted = Array.Empty<Guid>();
        if (input.Action == "remove" && cards.Length > 0)
        {
            // Never let a cascade discard offers. Imported documents may only have a source reference.
            deleted = await db.Database.SqlQuery<Guid>($"""
                SELECT p.id AS "Value" FROM accounting.partners p
                WHERE p.id=ANY({cards})
                  AND NOT EXISTS (SELECT 1 FROM accounting.partners WHERE merged_into=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.documents d WHERE d.native_partner_id=p.id OR
                     (d.source_account=p.source_account AND lower(coalesce(nullif(d.partner_ref,''),d.details->'partner'->>'external_id'))=lower(p.source_id)))
                  AND NOT EXISTS (SELECT 1 FROM accounting.settlements s WHERE s.source_account=p.source_account
                     AND lower(trim(s.partner_title)) IN (lower(trim(p.title)),lower(trim(p.source_title))))
                  AND NOT EXISTS (SELECT 1 FROM accounting.sales_ledger WHERE partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.purchase_lines WHERE partner_id=p.id OR native_partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.payment_bills WHERE partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.balance_partner_links WHERE partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.balance_row_links WHERE partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.partner_openings WHERE partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.sales_offers WHERE partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.recommendation_offers WHERE partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.settlement_offsets WHERE partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.pos_debt_repayments WHERE partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.pos_client_reminders WHERE partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.gift_certificates WHERE buyer_partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.supplier_offers WHERE partner_id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM accounting.supplier_shop_settings WHERE partner_id=p.id)
                  AND NOT coalesce(jsonb_path_exists(p.details,'$.agreements[*] ? (@ != null)'),false)
                """).ToArrayAsync(ct);
            if (deleted.Length > 0)
            {
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.partner_import_exclusions(source_account,source_id)
                    SELECT source_account,lower(source_id) FROM accounting.partners
                    WHERE id=ANY({deleted}) AND source_account <> 'polivalko-native' ON CONFLICT DO NOTHING;
                    DELETE FROM accounting.partner_distinct WHERE first_id=ANY({deleted}) OR second_id=ANY({deleted});
                    DELETE FROM accounting.partners WHERE id=ANY({deleted});
                    """, ct);
            }
        }

        var remaining = cards.Except(deleted).ToArray();
        if (remaining.Length > 0)
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.partners SET archived_at=CASE WHEN {restore} THEN NULL ELSE now() END
                WHERE id=ANY({remaining})
                """, ct);
        foreach (var id in deleted) audit.Record("accounting.partner_deleted", "Partner", id.ToString(), new { });
        foreach (var id in remaining)
            audit.Record(restore ? "accounting.partner_restored" : "accounting.partner_archived", "Partner", id.ToString(), new { });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new PartnerCleanupResult(deleted.Length, restore ? 0 : remaining.Length,
            restore ? remaining.Length : 0, ids.Length - cards.Length));
    }
}
