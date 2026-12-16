using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Accounting;

public sealed record PartnerMerge(List<Guid> Duplicates);
public sealed record DistinctPartners(List<Guid> Ids);
public sealed record DistinctPair(Guid FirstId, Guid SecondId);
internal sealed record MergeCard(Guid Id, Guid? MergedInto, bool HasMerged);

// Duplicate cards stay in the directory as aliases of their main card, so a merge can be undone.
internal static class PartnerMerges
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/partners/{id:guid}/merge", Merge).WithName("ConsoleMergeAccountingPartners")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<int>();
        group.MapPost("/partners/{id:guid}/unmerge", Unmerge).WithName("ConsoleUnmergeAccountingPartner")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<Guid>();
        group.MapGet("/partners/distinct", (PoliValkoDbContext db, CancellationToken ct) => db.Database.SqlQuery<DistinctPair>($"""
            SELECT first_id,second_id FROM accounting.partner_distinct ORDER BY first_id, second_id
            """).ToListAsync(ct)).WithName("ConsoleDistinctAccountingPartners").Produces<List<DistinctPair>>();
        group.MapPost("/partners/distinct", MarkDistinct).WithName("ConsoleMarkDistinctAccountingPartners")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<int>();
        group.MapPost("/partners/distinct/remove", UnmarkDistinct).WithName("ConsoleUnmarkDistinctAccountingPartners")
            .RequirePermission(PermissionKeys.AccountingEdit).Produces<int>();
    }

    // Marks every pair of the given cards as different partners.
    private static async Task<IResult> MarkDistinct(DistinctPartners input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var ids = (input.Ids ?? []).Distinct().ToArray();
        if (ids.Length is < 2 or > 20) return Problem("Оберіть від 2 до 20 карток.", 400);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var found = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM accounting.partners WHERE id=ANY({ids}) AND merged_into IS NULL AND archived_at IS NULL
            """).SingleAsync(ct);
        if (found != ids.Length) return Problem("Картку не знайдено або її вже об’єднано з іншою.", 404);
        var added = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.partner_distinct(first_id,second_id)
            SELECT a,b FROM unnest({ids}) a CROSS JOIN unnest({ids}) b WHERE a<b ON CONFLICT DO NOTHING
            """, ct);
        if (added > 0)
        {
            audit.Record("accounting.partners_marked_distinct", "Partner", string.Join(",", ids.Order()), new { Ids = ids });
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(added);
    }

    private static async Task<IResult> UnmarkDistinct(DistinctPartners input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var ids = (input.Ids ?? []).Distinct().ToArray();
        if (ids.Length != 2) return Problem("Оберіть дві картки.", 400);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var removed = await db.Database.ExecuteSqlAsync($"""
            DELETE FROM accounting.partner_distinct WHERE first_id=least({ids[0]},{ids[1]}) AND second_id=greatest({ids[0]},{ids[1]})
            """, ct);
        if (removed > 0)
        {
            audit.Record("accounting.partners_unmarked_distinct", "Partner", string.Join(",", ids.Order()), new { Ids = ids });
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(removed);
    }

    private static IResult Problem(string detail, int status = 409) => Results.Problem(detail: detail, statusCode: status);

    private static Task<List<MergeCard>> Lock(PoliValkoDbContext db, Guid[] ids, CancellationToken ct) =>
        db.Database.SqlQuery<MergeCard>($"""
            SELECT id,merged_into,EXISTS(SELECT 1 FROM accounting.partners c WHERE c.merged_into=p.id) AS has_merged
            FROM accounting.partners p WHERE id=ANY({ids}) AND archived_at IS NULL ORDER BY id FOR UPDATE
            """).ToListAsync(ct);

    private static async Task<IResult> Merge(Guid id, PartnerMerge input, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var duplicates = (input.Duplicates ?? []).Distinct().ToArray();
        if (duplicates.Length is 0 or > 20 || duplicates.Contains(id))
            return Problem("Оберіть від 1 до 20 інших карток.", 400);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var cards = await Lock(db, [id, .. duplicates], ct);
        if (cards.Count != duplicates.Length + 1) return Problem("Картку не знайдено.", 404);
        if (cards.Any(c => c.MergedInto != null)) return Problem("Одна з карток уже об’єднана з іншою.");
        if (cards.Any(c => c.Id != id && c.HasMerged))
            return Problem("До картки-дубля вже приєднано інші. Спершу скасуйте ті об’єднання або оберіть її основною.");
        Guid[] all = [id, .. duplicates];
        var namesakes = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.partner_distinct WHERE first_id=ANY({all}) AND second_id=ANY({all})
            """).AnyAsync(ct);
        if (namesakes) return Problem("Ці картки позначено як різних контрагентів. Спершу зніміть позначку в картці.");
        var clash = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.recommendation_offers a JOIN accounting.recommendation_offers b
                ON a.product_id=b.product_id AND a.partner_id<b.partner_id
            WHERE a.partner_id=ANY({all}) AND b.partner_id=ANY({all})
                AND (a.last_purchase IS NOT DISTINCT FROM b.last_purchase
                    OR (a.status IN ('offered','reserved') AND b.status IN ('offered','reserved')))
            """).AnyAsync(ct);
        if (clash) return Problem("Обом карткам уже запропоновано той самий товар. Закрийте одну з пропозицій і повторіть.");
        var supplierOfferClash = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM accounting.supplier_offers a JOIN accounting.supplier_offers b
                ON a.product_id=b.product_id AND a.partner_id<b.partner_id
            WHERE a.partner_id=ANY({all}) AND b.partner_id=ANY({all})
            """).AnyAsync(ct);
        if (supplierOfferClash)
            return Problem("Обидві картки містять прайс-позицію постачальника на той самий товар. Видаліть дубль у прайсі однієї з карток і повторіть.");
        foreach (var duplicate in duplicates)
        {
            await db.Database.ExecuteSqlAsync($"""
                WITH d AS (UPDATE accounting.documents SET native_partner_id={id} WHERE native_partner_id={duplicate} RETURNING id),
                hl AS (UPDATE accounting.balance_partner_links SET partner_id={id} WHERE partner_id={duplicate}
                    RETURNING report_id,heading_position),
                rl AS (UPDATE accounting.balance_row_links SET partner_id={id} WHERE partner_id={duplicate} RETURNING report_id,position),
                o AS (UPDATE accounting.partner_openings SET partner_id={id} WHERE partner_id={duplicate} RETURNING id),
                so AS (UPDATE accounting.sales_offers SET partner_id={id} WHERE partner_id={duplicate} RETURNING id),
                ro AS (UPDATE accounting.recommendation_offers SET partner_id={id} WHERE partner_id={duplicate} RETURNING id),
                off AS (UPDATE accounting.settlement_offsets SET partner_id={id} WHERE partner_id={duplicate} RETURNING id),
                pdr AS (UPDATE accounting.pos_debt_repayments SET partner_id={id} WHERE partner_id={duplicate} RETURNING id),
                pcr AS (UPDATE accounting.pos_client_reminders SET partner_id={id} WHERE partner_id={duplicate} RETURNING id),
                gc AS (UPDATE accounting.gift_certificates SET buyer_partner_id={id} WHERE buyer_partner_id={duplicate} RETURNING id),
                sup AS (UPDATE accounting.supplier_offers SET partner_id={id} WHERE partner_id={duplicate} RETURNING id),
                sss AS (UPDATE accounting.supplier_shop_settings SET partner_id={id}
                    WHERE partner_id={duplicate}
                      AND NOT EXISTS (SELECT 1 FROM accounting.supplier_shop_settings WHERE partner_id={id})
                    RETURNING partner_id),
                pb AS (UPDATE accounting.payment_bills SET partner_id={id} WHERE partner_id={duplicate} RETURNING id),
                p AS (UPDATE accounting.partners SET merged_into={id} WHERE id={duplicate} RETURNING id)
                INSERT INTO accounting.partner_merges(duplicate_id,main_id,moved)
                SELECT p.id,{id},jsonb_build_object(
                    'documents',(SELECT coalesce(jsonb_agg(id),'[]') FROM d),
                    'headingLinks',(SELECT coalesce(jsonb_agg(jsonb_build_array(report_id,heading_position)),'[]') FROM hl),
                    'rowLinks',(SELECT coalesce(jsonb_agg(jsonb_build_array(report_id,position)),'[]') FROM rl),
                    'openings',(SELECT coalesce(jsonb_agg(id),'[]') FROM o),
                    'salesOffers',(SELECT coalesce(jsonb_agg(id),'[]') FROM so),
                    'recommendationOffers',(SELECT coalesce(jsonb_agg(id),'[]') FROM ro),
                    'settlementOffsets',(SELECT coalesce(jsonb_agg(id),'[]') FROM off),
                    'posDebtRepayments',(SELECT coalesce(jsonb_agg(id),'[]') FROM pdr),
                    'posClientReminders',(SELECT coalesce(jsonb_agg(id),'[]') FROM pcr),
                    'giftCertificates',(SELECT coalesce(jsonb_agg(id),'[]') FROM gc),
                    'supplierOffers',(SELECT coalesce(jsonb_agg(id),'[]') FROM sup),
                    'supplierShopSettingsMoved',EXISTS(SELECT 1 FROM sss),
                    'paymentBills',(SELECT coalesce(jsonb_agg(id),'[]') FROM pb))
                FROM p
                """, ct);
            audit.Record("accounting.partner_merged", "Partner", duplicate.ToString(), new { MainId = id });
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(duplicates.Length);
    }

    // Moves back only what the merge moved and what still sits on the main card. Refuses when an opening was confirmed
    // on the main card through a moved link after the merge, so an opening never ends up on a different card than its link.
    private static async Task<IResult> Unmerge(Guid id, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var main = await db.Database.SqlQuery<Guid?>($"""
            SELECT main_id AS "Value" FROM accounting.partner_merges WHERE duplicate_id={id}
            """).SingleOrDefaultAsync(ct);
        if (main is not Guid mainId) return Problem("Цю картку не об’єднано з іншою.", 404);
        if ((await Lock(db, [id, mainId], ct)).Count != 2) return Problem("Спочатку відновіть картку з архіву.");
        var confirmedSince = await db.Database.SqlQuery<int>($"""
            WITH m AS (SELECT moved FROM accounting.partner_merges WHERE duplicate_id={id}),
            logged AS (SELECT (jsonb_array_elements_text(moved->'openings'))::uuid AS id FROM m),
            heading AS (SELECT (e->>0)::uuid AS report_id,(e->>1)::bigint AS heading_position FROM m,jsonb_array_elements(m.moved->'headingLinks') e),
            row_link AS (SELECT (e->>0)::uuid AS report_id,(e->>1)::bigint AS position FROM m,jsonb_array_elements(m.moved->'rowLinks') e)
            SELECT 1 AS "Value" FROM accounting.partner_openings o WHERE o.partner_id={mainId} AND o.id NOT IN (SELECT id FROM logged)
                AND ((o.report_id,o.heading_position) IN (SELECT * FROM heading) OR (o.report_id,o.position) IN (SELECT * FROM row_link))
            """).AnyAsync(ct);
        if (confirmedSince)
            return Problem("Після об’єднання за рядком цієї картки у звірці підтверджено борг на основній картці. Скасувати вже не можна.");
        var wouldSplitReturn = await db.Database.SqlQuery<int>($"""
            WITH moved AS (
                SELECT jsonb_array_elements_text(moved->'documents')::uuid AS id
                FROM accounting.partner_merges WHERE duplicate_id={id}
            )
            SELECT 1 AS "Value" FROM accounting.supplier_returns r JOIN accounting.documents d ON d.id=r.document_id
            WHERE d.native_partner_id={mainId} AND d.status IN ('draft','posted')
              AND ((r.document_id IN (SELECT id FROM moved)) <> (r.receipt_id IN (SELECT id FROM moved)))
            """).AnyAsync(ct);
        if (wouldSplitReturn)
            return Problem("Скасування об’єднання розділить закупівлю й повернення між постачальниками. Спочатку скасуйте або сторнуйте повернення.");
        var offsetSince = await db.Database.SqlQuery<int>($"""
            WITH m AS (SELECT moved FROM accounting.partner_merges WHERE duplicate_id={id}),
            logged_docs AS (SELECT (jsonb_array_elements_text(coalesce(moved->'documents','[]'::jsonb)))::uuid AS id FROM m),
            logged_openings AS (SELECT (jsonb_array_elements_text(coalesce(moved->'openings','[]'::jsonb)))::uuid AS id FROM m),
            logged_offsets AS (SELECT (jsonb_array_elements_text(coalesce(moved->'settlementOffsets','[]'::jsonb)))::uuid AS id FROM m)
            SELECT 1 AS "Value" FROM accounting.settlement_offsets s
            WHERE s.partner_id={mainId} AND s.id NOT IN (SELECT id FROM logged_offsets)
              AND (s.receivable_document_id IN (SELECT id FROM logged_docs)
                   OR s.payable_document_id IN (SELECT id FROM logged_docs)
                   OR s.receivable_opening_id IN (SELECT id FROM logged_openings)
                   OR s.payable_opening_id IN (SELECT id FROM logged_openings))
            """).AnyAsync(ct);
        if (offsetSince)
            return Problem("Після об’єднання проведено взаємозалік за документами цієї картки. Спочатку сторнуйте цей взаємозалік.");
        await db.Database.ExecuteSqlAsync($"""
            WITH m AS (SELECT moved FROM accounting.partner_merges WHERE duplicate_id={id}),
            logged_openings AS (SELECT (jsonb_array_elements_text(moved->'openings'))::uuid AS id FROM m),
            d AS (UPDATE accounting.documents SET native_partner_id={id} WHERE native_partner_id={mainId}
                AND id IN (SELECT (jsonb_array_elements_text(moved->'documents'))::uuid FROM m)),
            hl AS (UPDATE accounting.balance_partner_links l SET partner_id={id} WHERE l.partner_id={mainId}
                AND (l.report_id,l.heading_position) IN (SELECT (e->>0)::uuid,(e->>1)::bigint FROM m,jsonb_array_elements(m.moved->'headingLinks') e)),
            rl AS (UPDATE accounting.balance_row_links l SET partner_id={id} WHERE l.partner_id={mainId}
                AND (l.report_id,l.position) IN (SELECT (e->>0)::uuid,(e->>1)::bigint FROM m,jsonb_array_elements(m.moved->'rowLinks') e)),
            o AS (UPDATE accounting.partner_openings SET partner_id={id} WHERE partner_id={mainId}
                AND id IN (SELECT id FROM logged_openings)),
            so AS (UPDATE accounting.sales_offers SET partner_id={id} WHERE partner_id={mainId}
                AND id IN (SELECT (jsonb_array_elements_text(moved->'salesOffers'))::uuid FROM m)),
            ro AS (UPDATE accounting.recommendation_offers SET partner_id={id} WHERE partner_id={mainId}
                AND id IN (SELECT (jsonb_array_elements_text(moved->'recommendationOffers'))::uuid FROM m)),
            off AS (UPDATE accounting.settlement_offsets SET partner_id={id} WHERE partner_id={mainId}
                AND id IN (SELECT (jsonb_array_elements_text(coalesce(moved->'settlementOffsets','[]'::jsonb)))::uuid FROM m)),
            pdr AS (UPDATE accounting.pos_debt_repayments SET partner_id={id} WHERE partner_id={mainId}
                AND id IN (SELECT (jsonb_array_elements_text(coalesce(moved->'posDebtRepayments','[]'::jsonb)))::uuid FROM m)),
            pcr AS (UPDATE accounting.pos_client_reminders SET partner_id={id} WHERE partner_id={mainId}
                AND id IN (SELECT (jsonb_array_elements_text(coalesce(moved->'posClientReminders','[]'::jsonb)))::uuid FROM m)),
            gc AS (UPDATE accounting.gift_certificates SET buyer_partner_id={id} WHERE buyer_partner_id={mainId}
                AND id IN (SELECT (jsonb_array_elements_text(coalesce(moved->'giftCertificates','[]'::jsonb)))::uuid FROM m)),
            sup AS (UPDATE accounting.supplier_offers SET partner_id={id} WHERE partner_id={mainId}
                AND id IN (SELECT (jsonb_array_elements_text(coalesce(moved->'supplierOffers','[]'::jsonb)))::uuid FROM m)),
            sss AS (UPDATE accounting.supplier_shop_settings SET partner_id={id} WHERE partner_id={mainId}
                AND (SELECT coalesce((moved->>'supplierShopSettingsMoved')::boolean, false) FROM m)
                AND NOT EXISTS (SELECT 1 FROM accounting.supplier_shop_settings WHERE partner_id={id})),
            pb AS (UPDATE accounting.payment_bills SET partner_id={id} WHERE partner_id={mainId}
                AND id IN (SELECT (jsonb_array_elements_text(coalesce(moved->'paymentBills','[]'::jsonb)))::uuid FROM m)),
            p AS (UPDATE accounting.partners SET merged_into=NULL WHERE id={id})
            DELETE FROM accounting.partner_merges WHERE duplicate_id={id}
            """, ct);
        audit.Record("accounting.partner_unmerged", "Partner", id.ToString(), new { MainId = mainId });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(mainId);
    }
}
