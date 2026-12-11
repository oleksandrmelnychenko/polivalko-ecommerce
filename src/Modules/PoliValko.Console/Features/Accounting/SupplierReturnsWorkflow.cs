using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Accounting;

internal static partial class SupplierReturns
{
    private const string Changed = "Чернетку змінили. Оновіть картку і перевірте актуальні позиції.";
    private const string InactiveReceipt = "Повернути товар можна лише за проведеною прибутковою накладною.";

    // Settlement, catalog and supplier return operations use the same order: partner, documents, then stock.
    private static async Task<IResult?> Lock(PoliValkoDbContext db, Guid id, Guid receiptId, CancellationToken ct)
    {
        var partner = await db.Database.SqlQuery<Guid>($"""
            SELECT p.id AS "Value" FROM accounting.documents d JOIN accounting.partners p ON p.id=d.native_partner_id
            WHERE d.id={receiptId} AND d.kind='in' AND d.entity_type='invoice' AND d.source_account='polivalko-native'
              AND p.merged_into IS NULL FOR SHARE OF p
            """).ToListAsync(ct);
        if (partner.Count == 0) return Results.NotFound();
        Guid[] ids = [id, receiptId];
        await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM accounting.documents WHERE id=ANY({ids}) ORDER BY id FOR UPDATE
            """).ToListAsync(ct);
        var samePartner = await db.Database.SqlQuery<bool>($"""
            SELECT native_partner_id={partner[0]} AS "Value" FROM accounting.documents WHERE id={receiptId}
            """).SingleOrDefaultAsync(ct);
        return samePartner ? null : Conflict("Контрагента прибуткової накладної змінили. Оновіть картку.");
    }

    private static async Task<(ReturnHeader? Header, IResult? Error)> LockReturn(PoliValkoDbContext db, Guid id, CancellationToken ct)
    {
        var receiptId = await db.Database.SqlQuery<Guid>($"""
            SELECT receipt_id AS "Value" FROM accounting.supplier_returns WHERE document_id={id}
            """).SingleOrDefaultAsync(ct);
        if (receiptId == Guid.Empty) return (null, Results.NotFound());
        var error = await Lock(db,id,receiptId,ct);
        if (error != null) return (null,error);
        var header = await Find(db,id,ct);
        return header is null ? (null,Results.NotFound()) : (header,null);
    }

    private sealed record PricedLine(SupplierReturnSourceLine Source, decimal Quantity, decimal Amount);
    private sealed record DropshipReceiptLink(Guid? OutgoingId, string OutgoingNumber);
    private sealed record OutgoingDocInfo(Guid Id, string Status, string Number);
    private sealed record ProductQtyRow(Guid ProductId, decimal Quantity);

    private static async Task<IResult?> CheckDropshipReceiptReturnAllowedAsync(
        PoliValkoDbContext db,
        Guid receiptId,
        Guid currentReturnId,
        IReadOnlyList<PricedLine> lines,
        CancellationToken ct)
    {
        var link = await db.Database.SqlQuery<DropshipReceiptLink>($$"""
            SELECT coalesce(
                       CASE WHEN d.details->'dropship'->>'outgoingDocumentId' ~ '^[0-9a-fA-F-]{36}$'
                            THEN (d.details->'dropship'->>'outgoingDocumentId')::uuid END,
                       CASE WHEN d.parent_kind = 'out' AND d.parent_ref ~ '^[0-9a-fA-F-]{36}$'
                            THEN d.parent_ref::uuid END
                   ) AS outgoing_id,
                   coalesce(nullif(d.details->'dropship'->>'outgoingNumber', ''), coalesce(d.parent_ref, '')) AS outgoing_number
            FROM accounting.documents d
            WHERE d.id = {{receiptId}}
              AND d.details->'dropship'->>'role' = 'incoming'
            """).SingleOrDefaultAsync(ct);

        if (link?.OutgoingId is not { } outgoingId)
        {
            return null;
        }

        var outgoing = await db.Database.SqlQuery<OutgoingDocInfo>($"""
            SELECT id, coalesce(status, '') AS status, coalesce(nullif(number, ''), source_id) AS number
            FROM accounting.documents
            WHERE id = {outgoingId}
            """).SingleOrDefaultAsync(ct);

        if (outgoing is null || outgoing.Status == "cancelled")
        {
            return null;
        }

        var outNumber = string.IsNullOrWhiteSpace(outgoing.Number) ? link.OutgoingNumber : outgoing.Number;
        var outIdText = outgoing.Id.ToString();

        var customerReturnedRows = await db.Database.SqlQuery<ProductQtyRow>($$"""
            SELECT (p->'product'->>'id')::uuid AS product_id,
                   sum((p->>'quantity')::numeric) AS quantity
            FROM accounting.documents cr
            CROSS JOIN LATERAL jsonb_array_elements(
                CASE WHEN jsonb_typeof(cr.details->'products') = 'array' THEN cr.details->'products' ELSE '[]'::jsonb END
            ) AS p
            WHERE cr.source_account = 'polivalko-native'
              AND cr.entity_type = 'customerReturn'
              AND cr.status = 'posted'
              AND lower(cr.parent_ref) = lower({{outIdText}})
              AND cr.parent_kind IN ('invoice', 'out')
              AND (p->'product'->>'id') ~ '^[0-9a-fA-F-]{36}$'
            GROUP BY (p->'product'->>'id')::uuid
            """).ToListAsync(ct);

        if (customerReturnedRows.Count == 0)
        {
            return Conflict($"Цю прибуткову створено в парі з видатковою прямої поставки № {outNumber}. Повернення постачальнику можливе лише після проведення повернення товару від покупця за видатковою накладною.");
        }

        var customerReturnedByProduct = customerReturnedRows.ToDictionary(r => r.ProductId, r => r.Quantity);

        var alreadyReturnedRows = await db.Database.SqlQuery<ProductQtyRow>($$"""
            SELECT (p->'product'->>'id')::uuid AS product_id,
                   sum(srl.quantity) AS quantity
            FROM accounting.supplier_returns sr
            JOIN accounting.documents srd ON srd.id = sr.document_id AND srd.status = 'posted' AND srd.id <> {{currentReturnId}}
            JOIN accounting.documents rec ON rec.id = sr.receipt_id
            JOIN accounting.supplier_return_lines srl ON srl.document_id = sr.document_id
            CROSS JOIN LATERAL jsonb_array_elements(rec.details->'products') WITH ORDINALITY AS line(p, pos)
            WHERE srl.source_position = line.pos
              AND rec.source_account = 'polivalko-native'
              AND rec.entity_type = 'invoice'
              AND rec.kind = 'in'
              AND rec.details->'dropship'->>'role' = 'incoming'
              AND (
                  lower(coalesce(rec.parent_ref, '')) = lower({{outIdText}})
                  OR lower(coalesce(rec.details->'dropship'->>'outgoingDocumentId', '')) = lower({{outIdText}})
              )
              AND (p->'product'->>'id') ~ '^[0-9a-fA-F-]{36}$'
            GROUP BY (p->'product'->>'id')::uuid
            """).ToListAsync(ct);

        var alreadyReturnedByProduct = alreadyReturnedRows.ToDictionary(r => r.ProductId, r => r.Quantity);

        foreach (var group in lines.GroupBy(l => l.Source.ProductId))
        {
            var requested = group.Sum(l => l.Quantity);
            var customerQty = customerReturnedByProduct.GetValueOrDefault(group.Key, 0m);
            var priorSupplierQty = alreadyReturnedByProduct.GetValueOrDefault(group.Key, 0m);
            if (priorSupplierQty + requested > customerQty)
            {
                var title = group.First().Source.Title;
                return Conflict($"«{title}»: за видатковою прямої поставки № {outNumber} покупець повернув {customerQty:0.###}, тому постачальнику не можна повернути більше цієї кількості.");
            }
        }

        return null;
    }

    private static (List<PricedLine> Lines, IResult? Error) Price(IEnumerable<SupplierReturnSelection> selection,
        List<SupplierReturnSourceLine> source)
    {
        var lookup = source.ToDictionary(line => line.Position);
        var priced = new List<PricedLine>();
        foreach (var item in selection)
        {
            if (!lookup.TryGetValue(item.Position, out var line))
                return ([], Invalid($"У первинній накладній немає рядка {item.Position}."));
            if (item.Quantity > line.RemainingQuantity)
                return ([], Conflict($"Рядок {item.Position}, «{line.Title}». За цією поставкою залишилось для повернення {line.RemainingQuantity:0.###}."));
            // Aggregate rounding preserves the original kopecks over many fractional returns. Undoing
            // an earlier return can leave an odd kopeck; the last remaining unit takes the exact residual.
            var remainingAmount = line.Total - line.ReturnedAmount;
            var amount = item.Quantity == line.RemainingQuantity ? remainingAmount
                : Math.Clamp(decimal.Round((line.ReturnedQuantity + item.Quantity) * line.Price, 2, MidpointRounding.AwayFromZero)
                    - line.ReturnedAmount, 0m, remainingAmount);
            priced.Add(new(line,item.Quantity,amount));
        }
        return (priced,null);
    }

    private static Task<IResult> Create(SupplierReturnDraft draft, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct) =>
        Save(draft,null,http,db,audit,ct);

    private static Task<IResult> Edit(Guid id, SupplierReturnChange change, HttpContext http, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct) =>
        change.Draft == null || id != change.Draft.Id || string.IsNullOrWhiteSpace(change.Revision)
            ? Task.FromResult(Invalid("Перевірте номер і версію чернетки.")) : Save(change.Draft,change.Revision,http,db,audit,ct);

    private static async Task<IResult> Save(SupplierReturnDraft draft, string? revision, HttpContext http, PoliValkoDbContext db,
        IAuditLog audit, CancellationToken ct)
    {
        if (draft.Id == Guid.Empty || draft.ReceiptId == Guid.Empty || draft.Id == draft.ReceiptId || draft.Day == default ||
            string.IsNullOrWhiteSpace(draft.Reason) || draft.Reason.Trim().Length > 500 || draft.Lines is not { Count: > 0 and <= 250 } ||
            draft.Lines.Any(l => l is null || l.Position < 1 || l.Quantity is <= 0 or > 1000000 || decimal.Round(l.Quantity,3) != l.Quantity) ||
            draft.Lines.Select(l => l.Position).Distinct().Count() != draft.Lines.Count)
            return Invalid("Вкажіть первинну накладну, дату, причину до 500 символів та додатні кількості до тисячних у різних рядках.");
        draft = draft with { Reason = draft.Reason.Trim(), Lines = draft.Lines.OrderBy(l => l.Position).ToList() };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await Lock(db,draft.Id,draft.ReceiptId,ct) is { } lockError) return lockError;
        var existing = await Find(db,draft.Id,ct);
        var request = JsonSerializer.Serialize(draft);
        if (revision == null && existing != null)
        {
            var same = await db.Database.SqlQuery<bool>($"""
                SELECT details->'request'={request}::jsonb AS "Value" FROM accounting.documents WHERE id={draft.Id}
                """).SingleAsync(ct);
            return same ? Results.Ok(draft.Id) : Conflict("Цей код повернення вже використано для іншої чернетки.");
        }
        if (revision != null)
        {
            if (existing == null) return Results.NotFound();
            if (existing.ReceiptId != draft.ReceiptId) return Invalid("У збереженому поверненні не можна змінити первинну накладну.");
            if (existing.Status != "draft" || existing.Revision != revision) return Conflict(Changed);
        }
        var receipt = await FindReceipt(db,draft.ReceiptId,ct);
        if (receipt is null) return Results.NotFound();
        if (receipt.Status != "posted") return Conflict(InactiveReceipt);
        if (draft.Day < receipt.Day) return Invalid("Дата передачі товару не може передувати даті первинної накладної.");
        var (lines,error) = Price(draft.Lines,await SourceLines(db,draft.ReceiptId,ct));
        if (error != null) return error;
        if (await CheckDropshipReceiptReturnAllowedAsync(db, draft.ReceiptId, draft.Id, lines, ct) is { } dropshipError)
            return dropshipError;
        var total = lines.Sum(l => l.Amount);
        var details = JsonSerializer.Serialize(new { request = draft, products = lines.Select(l => new
        {
            product = new { id = l.Source.ProductId, title = l.Source.Title, sku = l.Source.Sku },
            store = new { external_id = receipt.StoreId, title = receipt.Store }, quantity = l.Quantity,
            price = l.Source.Price, total = l.Amount, sourcePosition = l.Source.Position
        }) });
        if (existing == null)
        {
            // Reserve the operation ID across receipts, even after its draft is deleted.
            // The transaction releases this reservation if creating the document fails.
            var claimed = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.supplier_return_ids(id) VALUES({draft.Id}) ON CONFLICT DO NOTHING
                """,ct);
            if (claimed == 0) return Conflict("Цей код повернення вже використано. Для нового повернення створіть нову чернетку.");
            var inserted = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(id,source_account,source_id,entity_type,kind,number,day,status,organization_id,organization,
                    store_ids,partner_ref,partner_title,parent_ref,parent_kind,currency,total,details,native_partner_id,native_org_id,native_store_id)
                SELECT {draft.Id},d.source_account,{draft.Id.ToString()},'supplierReturn','supplierReturn',
                    'ПП-'||nextval('accounting.supplier_return_numbers'),{draft.Day},'draft',d.organization_id,d.organization,d.store_ids,d.partner_ref,
                    d.partner_title,d.source_id,d.kind,d.currency,{total},{details}::jsonb,d.native_partner_id,d.native_org_id,d.native_store_id
                FROM accounting.documents d WHERE d.id={draft.ReceiptId} ON CONFLICT DO NOTHING
                """,ct);
            if (inserted == 0) return Conflict("Цей код документа вже використано.");
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.supplier_returns(document_id,receipt_id,reason,created_by)
                VALUES({draft.Id},{draft.ReceiptId},{draft.Reason},{http.User.StaffName()})
                """,ct);
        }
        else
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.documents SET day={draft.Day},total={total},details={details}::jsonb WHERE id={draft.Id}
                """,ct);
            await db.Database.ExecuteSqlAsync($"UPDATE accounting.supplier_returns SET reason={draft.Reason} WHERE document_id={draft.Id}",ct);
            await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.supplier_return_lines WHERE document_id={draft.Id}",ct);
            await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.product_document_lines WHERE document_id={draft.Id}",ct);
            // The register_product_lines trigger indexes new documents only.
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.product_document_lines(document_id,position,source_account,product_ref)
                SELECT {draft.Id},n::int,'polivalko-native',lower(p->'product'->>'id')
                FROM jsonb_array_elements({details}::jsonb->'products') WITH ORDINALITY AS v(p,n)
                """,ct);
        }
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.supplier_return_lines(document_id,source_position,quantity,amount)
            SELECT {draft.Id},(p->>'sourcePosition')::int,(p->>'quantity')::numeric,(p->>'total')::numeric
            FROM jsonb_array_elements({details}::jsonb->'products') p
            """,ct);
        audit.Record(existing == null ? "accounting.supplier_return_created" : "accounting.supplier_return_updated",
            "AccountingDocument",draft.Id.ToString(),new { draft.ReceiptId,draft.Day,draft.Reason,total });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(draft.Id);
    }

    private static async Task<IResult> Delete(Guid id, string? expectedRevision, PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(expectedRevision)) return Invalid("Потрібна версія чернетки.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (row,error) = await LockReturn(db,id,ct);
        if (row == null) return error!;
        if (row.Status != "draft" || row.Revision != expectedRevision) return Conflict(Changed);
        await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.product_document_lines WHERE document_id={id}",ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM accounting.documents WHERE id={id}",ct);
        audit.Record("accounting.supplier_return_deleted","AccountingDocument",id.ToString(),new { row.ReceiptId,row.Number,row.Reason });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static async Task<IResult> Post(Guid id, SupplierReturnConfirmation confirmation, HttpContext http, PoliValkoDbContext db,
        ICatalogReservations reservations, IOutbox outbox, IAuditLog audit, TimeProvider time, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (row,error) = await LockReturn(db,id,ct);
        if (row == null) return error!;
        if (confirmation.Revision != row.Revision) return Conflict(Changed);
        if (row.Status == "posted") return Results.Ok(id);
        if (row.Status != "draft") return Conflict("Провести можна лише чернетку повернення.");
        if (row.Day > KyivTime.Today(time)) return Conflict("Дата фактичної передачі товару ще не настала.");
        var receipt = await FindReceipt(db,row.ReceiptId,ct);
        if (receipt?.Status != "posted") return Conflict(InactiveReceipt);
        var saved = await Lines(db,id,ct);
        var (lines,priceError) = Price(saved.Select(l => new SupplierReturnSelection(l.Position,l.Quantity)),
            await SourceLines(db,row.ReceiptId,ct));
        if (priceError != null) return priceError;
        if (await CheckDropshipReceiptReturnAllowedAsync(db, row.ReceiptId, id, lines, ct) is { } dropshipError)
            return dropshipError;
        for (var i = 0; i < saved.Count; i++)
        {
            if (saved[i].Amount == lines[i].Amount) continue;
            var culture = CultureInfo.GetCultureInfo("uk-UA");
            return Conflict($"Сума рядка {saved[i].Position} змінилася з {saved[i].Amount.ToString("F2", culture)} до {lines[i].Amount.ToString("F2", culture)} грн. Перевірте й повторно збережіть чернетку.");
        }
        var quantities = lines.GroupBy(l => l.Source.ProductId).ToDictionary(g => g.Key,g => g.Sum(l => l.Quantity));
        var ids = quantities.Keys.Order().ToArray();
        var lockConflict = await StockPosting.LockAsync(db,reservations,receipt.OrgId,receipt.StoreId,ids,row.Day,
            "Дата повернення передує початковому залишку товару на складі.",ct);
        if (lockConflict != null) return Conflict(lockConflict);
        var current = await StockPosting.QuantitiesAsync(db,receipt.OrgId,receipt.StoreId,ids,ct);
        var reserved = await StockPosting.ReservedAsync(db,receipt.OrgId,receipt.StoreId,ids,ct);
        foreach (var product in ids)
        {
            var stock = current.GetValueOrDefault(product);
            var held = reserved.GetValueOrDefault(product);
            if (stock - held < quantities[product])
                return Conflict($"«{lines.First(l => l.Source.ProductId == product).Source.Title}»: на вихідному складі {stock:0.###}, у резерві {held:0.###}, потрібно {quantities[product]:0.###}.");
        }
        var (applied,synced) = await StockPosting.ApplyAsync(db,id,receipt.OrgId,receipt.StoreId,ids,ids.Select(p => -quantities[p]).ToArray(),ct);
        if (!applied) return Conflict(StockPosting.ShopConflict);
        var staff = http.User.StaffName();
        await db.Database.ExecuteSqlAsync($"UPDATE accounting.documents SET status='posted' WHERE id={id}",ct);
        await db.Database.ExecuteSqlAsync($"UPDATE accounting.supplier_returns SET posted_at=now(),posted_by={staff} WHERE document_id={id}",ct);
        var autoOffsetAmount = await SupplierReturnSettlements.ApplyAsync(db,id,row.ReceiptId,staff,ct);
        if (synced > 0) outbox.Enqueue(new StockAvailabilityChanged());
        audit.Record("accounting.supplier_return_posted","AccountingDocument",id.ToString(),new { row.ReceiptId,row.Day,row.Reason,row.Total,autoOffsetAmount });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }

    private static async Task<IResult> Unpost(Guid id, HttpContext http, PoliValkoDbContext db, ICatalogReservations reservations,
        IOutbox outbox, IAuditLog audit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (row,error) = await LockReturn(db,id,ct);
        if (row == null) return error!;
        if (row.Status == "cancelled") return Results.Ok(id);
        if (row.Status != "posted") return Conflict("Сторнувати можна лише проведене повернення.");
        var receipt = await FindReceipt(db,row.ReceiptId,ct);
        if (receipt is null) return Results.NotFound();
        if (await SupplierReturnSettlements.ReverseAsync(db,id,ct) is { } settlementConflict) return Conflict(settlementConflict);
        var movements = await StockPosting.PostedMovementsAsync(db,id,ct);
        var lockConflict = await StockPosting.LockStoresAsync(db,reservations,receipt.OrgId,[receipt.StoreId],
            movements.Select(m => m.ProductId).ToArray(),null,"",ct);
        if (lockConflict != null) return Conflict(lockConflict);
        var (conflict,synced) = await StockPosting.ReverseAsync(db,id,receipt.OrgId,movements,ct);
        if (conflict != null) return Conflict(conflict);
        await db.Database.ExecuteSqlAsync($"UPDATE accounting.documents SET status='cancelled' WHERE id={id}",ct);
        await db.Database.ExecuteSqlAsync($"UPDATE accounting.supplier_returns SET cancelled_by={http.User.StaffName()},cancelled_at=now() WHERE document_id={id}",ct);
        if (synced > 0) outbox.Enqueue(new StockAvailabilityChanged());
        audit.Record("accounting.supplier_return_unposted","AccountingDocument",id.ToString(),new { row.ReceiptId,row.Day,row.Reason,row.Total });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(id);
    }
}
