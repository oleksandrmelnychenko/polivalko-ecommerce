using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Storefront;

namespace PoliValko.Console.Features.Accounting;

public sealed record DropshipSupplierOption(
    Guid PartnerId,
    string PartnerTitle,
    decimal PurchasePrice,
    decimal StockQuantity,
    int? LeadTimeDays,
    bool HasPricelist,
    DateTimeOffset? UpdatedAt);

public sealed record DropshipPreviewLine(
    Guid ProductId,
    string Title,
    string Sku,
    string Unit,
    decimal RequestedQty,
    decimal SalePrice,
    decimal WarehouseAvailable,
    decimal ShortageQty,
    Guid? SuggestedSupplierId,
    decimal? SuggestedPurchasePrice,
    List<DropshipSupplierOption> Suppliers);

public sealed record DropshipPreviewDto(
    Guid DocumentId,
    string Number,
    DateOnly Day,
    string Revision,
    Guid OrgId,
    string Organization,
    Guid StoreId,
    string Store,
    Guid PartnerId,
    string PartnerTitle,
    List<DropshipPreviewLine> Lines);

public sealed record DropshipLineRequest(
    Guid ProductId,
    Guid SupplierPartnerId,
    decimal DropshipQty,
    decimal PurchasePrice);

public sealed record PostDropshipRequest(
    string Revision,
    List<DropshipLineRequest> Lines,
    string? TrackingNumber = null,
    string? Comment = null);

public sealed record DropshipCreatedReceiptDto(
    Guid Id,
    string Number,
    Guid SupplierPartnerId,
    string SupplierTitle,
    decimal Total);

public sealed record PostDropshipResultDto(
    Guid OutgoingDocumentId,
    string OutgoingNumber,
    string? TrackingNumber,
    decimal TotalDropshipCost,
    List<DropshipCreatedReceiptDto> IncomingDocuments);

internal static class DropshipWorkflow
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/documents/{id:guid}/dropship-preview", Preview)
            .WithName("ConsoleGetDropshipPreview")
            .Produces<DropshipPreviewDto>();

        group.MapPost("/documents/{id:guid}/dropship-post", PostDropship)
            .RequirePermission(PermissionKeys.AccountingEdit)
            .RequirePermission(PermissionKeys.AccountingPost)
            .WithName("ConsolePostDropshipInvoice")
            .Produces<PostDropshipResultDto>();
    }

    private sealed record OutgoingDocHeader(
        Guid Id,
        string Status,
        string Kind,
        string Number,
        DateOnly Day,
        string Revision,
        Guid OrgId,
        string Organization,
        Guid StoreId,
        string Store,
        Guid PartnerId,
        string PartnerTitle);

    private sealed record OutgoingLineRow(
        Guid ProductId,
        string Title,
        string Sku,
        string Unit,
        decimal Quantity,
        decimal Price,
        decimal WarehouseAvailable);

    private sealed record OfferOptionRow(
        Guid ProductId,
        Guid PartnerId,
        string PartnerTitle,
        decimal PurchasePrice,
        decimal StockQuantity,
        int? LeadTimeDays,
        DateTimeOffset UpdatedAt);

    private sealed record HistoricalPurchaseRow(
        Guid ProductId,
        Guid PartnerId,
        string PartnerTitle,
        decimal PurchasePrice);

    private sealed record SupplierOfferStockLockRow(Guid ProductId, decimal StockQuantity);

    private static async Task<IResult> Preview(Guid id, PoliValkoDbContext db, CancellationToken ct)
    {
        var doc = await db.Database.SqlQuery<OutgoingDocHeader>($"""
            SELECT d.id,
                   d.status,
                   d.kind,
                   coalesce(d.number, '') AS number,
                   d.day,
                   md5((d.details->'request')::text) AS revision,
                   d.native_org_id AS org_id,
                   coalesce(o.title, d.organization, '') AS organization,
                   d.native_store_id AS store_id,
                   coalesce(s.title, '') AS store,
                   d.native_partner_id AS partner_id,
                   coalesce(pt.title, d.partner_title, '') AS partner_title
            FROM accounting.documents d
            LEFT JOIN accounting.references o ON o.id = d.native_org_id
            LEFT JOIN accounting.references s ON s.id = d.native_store_id
            LEFT JOIN accounting.partners pt ON pt.id = d.native_partner_id
            WHERE d.id = {id}
              AND d.source_account = 'polivalko-native'
              AND d.entity_type = 'invoice'
              AND d.kind = 'out'
              AND d.native_org_id IS NOT NULL
              AND d.native_store_id IS NOT NULL
              AND d.native_partner_id IS NOT NULL
            """).SingleOrDefaultAsync(ct);

        if (doc is null) return Results.NotFound();
        if (doc.Status != "draft") return Conflict("Дропшипінг можна оформити лише для чернетки видаткової накладної.");

        var lines = await db.Database.SqlQuery<OutgoingLineRow>($"""
            SELECT (p->'product'->>'id')::uuid AS product_id,
                   coalesce(nullif(cp.display_name, ''), cp.name, p->'product'->>'title', '') AS title,
                   coalesce(cp.sku, p->'product'->>'sku', '') AS sku,
                   coalesce((SELECT nullif(trim(a.value), '')
                             FROM catalog.product_attributes a
                             WHERE a.product_id = cp.id
                               AND lower(trim(a.name)) IN ('одиниця виміру', 'од. виміру', 'одиниця', 'unit')
                             ORDER BY a.sort_order, a.id
                             LIMIT 1), 'шт') AS unit,
                   sum((p->>'quantity')::numeric) AS quantity,
                   max((p->>'price')::numeric) AS price,
                   GREATEST(0::numeric, coalesce(w.quantity, 0) - coalesce(ps.reserved_quantity, 0)) AS warehouse_available
            FROM accounting.documents d
            CROSS JOIN LATERAL jsonb_array_elements(d.details->'products') p
            LEFT JOIN catalog.products cp ON cp.id = (p->'product'->>'id')::uuid
            LEFT JOIN accounting.warehouse_stock w
                   ON w.org_id = d.native_org_id
                  AND w.store_id = d.native_store_id
                  AND w.product_id = (p->'product'->>'id')::uuid
            LEFT JOIN catalog.product_stock ps
                   ON ps.product_id = (p->'product'->>'id')::uuid
                  AND ps.warehouse_org_id = d.native_org_id
                  AND ps.warehouse_store_id = d.native_store_id
            WHERE d.id = {id}
            GROUP BY (p->'product'->>'id')::uuid, cp.id, cp.display_name, cp.name, cp.sku, p->'product'->>'title', p->'product'->>'sku', w.quantity, ps.reserved_quantity
            ORDER BY min(coalesce(nullif(cp.display_name, ''), cp.name, p->'product'->>'title', '')), (p->'product'->>'id')::uuid
            """).ToListAsync(ct);

        var productIds = lines.Select(l => l.ProductId).Distinct().ToArray();
        var offersByProduct = new Dictionary<Guid, List<DropshipSupplierOption>>();

        if (productIds.Length > 0)
        {
            var offers = await db.Database.SqlQuery<OfferOptionRow>($"""
                SELECT o.product_id,
                       o.partner_id,
                       pt.title AS partner_title,
                       o.purchase_price,
                       o.stock_quantity,
                       o.lead_time_days,
                       o.updated_at
                FROM accounting.supplier_offers o
                JOIN accounting.partners pt ON pt.id = o.partner_id AND pt.merged_into IS NULL
                WHERE o.product_id = ANY({productIds})
                  AND NOT o.is_disabled
                ORDER BY o.product_id, (o.stock_quantity > 0) DESC, o.purchase_price ASC, pt.title, o.partner_id, o.id
                """).ToListAsync(ct);

            foreach (var o in offers)
            {
                if (!offersByProduct.TryGetValue(o.ProductId, out var list))
                    offersByProduct[o.ProductId] = list = [];
                list.Add(new DropshipSupplierOption(
                    o.PartnerId,
                    o.PartnerTitle,
                    o.PurchasePrice,
                    o.StockQuantity,
                    o.LeadTimeDays,
                    HasPricelist: true,
                    o.UpdatedAt));
            }

            var history = await db.Database.SqlQuery<HistoricalPurchaseRow>($"""
                SELECT DISTINCT ON (l.product_ref)
                       l.product_ref::uuid AS product_id,
                       d.native_partner_id AS partner_id,
                       coalesce(pt.title, d.partner_title, '') AS partner_title,
                       (d.details->'products'->(l.position - 1)->>'price')::numeric AS purchase_price
                FROM accounting.product_document_lines l
                JOIN accounting.documents d ON d.id = l.document_id
                JOIN accounting.partners pt ON pt.id = d.native_partner_id AND pt.merged_into IS NULL
                WHERE l.source_account = 'polivalko-native'
                  AND l.product_ref = ANY({productIds.Select(g => g.ToString().ToLowerInvariant()).ToArray()})
                  AND d.status = 'posted'
                  AND d.entity_type = 'invoice'
                  AND d.kind = 'in'
                  AND d.native_partner_id IS NOT NULL
                  AND (d.details->'products'->(l.position - 1)->>'price') ~ '^[0-9]+(\.[0-9]+)?$'
                ORDER BY l.product_ref, d.day DESC NULLS LAST, d.id DESC, l.position DESC
                """).ToListAsync(ct);

            foreach (var h in history)
            {
                if (!offersByProduct.TryGetValue(h.ProductId, out var list))
                    offersByProduct[h.ProductId] = list = [];
                if (list.All(x => x.PartnerId != h.PartnerId))
                {
                    list.Add(new DropshipSupplierOption(
                        h.PartnerId,
                        h.PartnerTitle,
                        h.PurchasePrice,
                        StockQuantity: 0m,
                        LeadTimeDays: null,
                        HasPricelist: false,
                        UpdatedAt: null));
                }
            }
        }

        var previewLines = lines.Select(l =>
        {
            var shortage = Math.Max(0m, l.Quantity - l.WarehouseAvailable);
            var suppliers = offersByProduct.GetValueOrDefault(l.ProductId) ?? [];
            var best = suppliers.FirstOrDefault(s => s.HasPricelist && s.StockQuantity >= Math.Max(shortage, 0.001m))
                ?? suppliers.FirstOrDefault(s => s.HasPricelist && s.StockQuantity > 0)
                ?? suppliers.FirstOrDefault();

            return new DropshipPreviewLine(
                l.ProductId,
                l.Title,
                l.Sku,
                l.Unit,
                l.Quantity,
                l.Price,
                l.WarehouseAvailable,
                shortage,
                best?.PartnerId,
                best?.PurchasePrice,
                suppliers);
        }).ToList();

        return Results.Ok(new DropshipPreviewDto(
            doc.Id,
            doc.Number,
            doc.Day,
            doc.Revision,
            doc.OrgId,
            doc.Organization,
            doc.StoreId,
            doc.Store,
            doc.PartnerId,
            doc.PartnerTitle,
            previewLines));
    }

    private sealed record PartnerLookupRow(Guid Id, string Title, string SourceId);
    private sealed record ProductMetaRow(Guid Id, string Name, string Sku);

    private static async Task<IResult> PostDropship(
        Guid id,
        PostDropshipRequest input,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        IOutbox outbox,
        IAuditLog audit,
        IStorefrontCache storefront,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Revision))
            return Invalid("Невідома версія чернетки.");
        if (input.Lines is not { Count: > 0 and <= 250 })
            return Invalid("Оберіть хоча б одну позицію для дропшипінгу / дозабору від постачальника.");
        if (input.TrackingNumber is { Length: > 80 })
            return Invalid("Номер ТТН має бути до 80 символів.");
        if (input.Comment is { Length: > 500 })
            return Invalid("Коментар має бути до 500 символів.");

        foreach (var line in input.Lines)
        {
            if (line.ProductId == Guid.Empty || line.SupplierPartnerId == Guid.Empty)
                return Invalid("Вкажіть товар і постачальника для кожного рядка дропшипінгу.");
            if (line.DropshipQty is <= 0 or > 1_000_000 || decimal.Round(line.DropshipQty, 3) != line.DropshipQty)
                return Invalid("Кількість дропшипінгу має бути більшою за 0, до тисячних.");
            if (line.PurchasePrice is < 0 or > 100_000_000 || decimal.Round(line.PurchasePrice, 2) != line.PurchasePrice)
                return Invalid("Закупівельна ціна має бути від 0 до копійки.");
        }

        var duplicatePair = input.Lines
            .GroupBy(l => (l.ProductId, l.SupplierPartnerId))
            .Any(g => g.Count() > 1);
        if (duplicatePair)
            return Invalid("Дублювання пари «товар + постачальник» у запиті дропшипінгу.");

        var tracking = string.IsNullOrWhiteSpace(input.TrackingNumber) ? null : input.TrackingNumber.Trim();
        var comment = string.IsNullOrWhiteSpace(input.Comment) ? null : input.Comment.Trim();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var doc = (await db.Database.SqlQuery<OutgoingDocHeader>($"""
            SELECT d.id,
                   d.status,
                   d.kind,
                   coalesce(d.number, '') AS number,
                   d.day,
                   md5((d.details->'request')::text) AS revision,
                   d.native_org_id AS org_id,
                   coalesce(o.title, d.organization, '') AS organization,
                   d.native_store_id AS store_id,
                   coalesce(s.title, '') AS store,
                   d.native_partner_id AS partner_id,
                   coalesce(pt.title, d.partner_title, '') AS partner_title
            FROM accounting.documents d
            LEFT JOIN accounting.references o ON o.id = d.native_org_id
            LEFT JOIN accounting.references s ON s.id = d.native_store_id
            LEFT JOIN accounting.partners pt ON pt.id = d.native_partner_id
            WHERE d.id = {id}
              AND d.source_account = 'polivalko-native'
              AND d.entity_type = 'invoice'
              AND d.kind = 'out'
              AND d.native_org_id IS NOT NULL
              AND d.native_store_id IS NOT NULL
              AND d.native_partner_id IS NOT NULL
            FOR UPDATE OF d
            """).ToListAsync(ct)).SingleOrDefault();

        if (doc is null) return Results.NotFound();
        if (doc.Revision != input.Revision)
            return Conflict("Чернетку змінили. Оновіть картку перед оформленням дропшипінгу.");
        if (doc.Status != "draft")
            return Conflict("Дропшипінг можна оформити лише для чернетки видаткової накладної.");

        var recOffer = await RecommendationOfferWorkflow.ForInvoice(id, db, ct);
        if (recOffer != null)
            return Conflict("Цю накладну прив’язано до резерву пропозиції. Проведіть її стандартним способом.");

        var outLines = await db.Database.SqlQuery<OutgoingLineRow>($"""
            SELECT (p->'product'->>'id')::uuid AS product_id,
                   coalesce(nullif(cp.display_name, ''), cp.name, p->'product'->>'title', '') AS title,
                   coalesce(cp.sku, p->'product'->>'sku', '') AS sku,
                   'шт'::text AS unit,
                   sum((p->>'quantity')::numeric) AS quantity,
                   max((p->>'price')::numeric) AS price,
                   0::numeric AS warehouse_available
            FROM accounting.documents d
            CROSS JOIN LATERAL jsonb_array_elements(d.details->'products') p
            LEFT JOIN catalog.products cp ON cp.id = (p->'product'->>'id')::uuid
            WHERE d.id = {id}
            GROUP BY (p->'product'->>'id')::uuid, cp.display_name, cp.name, cp.sku, p->'product'->>'title', p->'product'->>'sku'
            """).ToListAsync(ct);

        if (outLines.Count == 0)
            return Conflict("Додайте товарні позиції у видаткову накладну.");

        var outByProduct = outLines.ToDictionary(l => l.ProductId);
        foreach (var g in input.Lines.GroupBy(l => l.ProductId))
        {
            if (!outByProduct.TryGetValue(g.Key, out var outLine))
                return Invalid("Товар із запиту дропшипінгу відсутній у видатковій накладній.");
            var totalDrop = g.Sum(x => x.DropshipQty);
            if (totalDrop > outLine.Quantity)
                return Invalid($"Кількість дропшипінгу для «{outLine.Title}» ({totalDrop:0.###}) перевищує кількість у накладній ({outLine.Quantity:0.###}).");
        }

        var allProductIds = outLines.Select(l => l.ProductId).Distinct().OrderBy(x => x).ToArray();
        var products = await db.Database.SqlQuery<ProductMetaRow>($"""
            SELECT id, coalesce(nullif(display_name, ''), name) AS name, sku
            FROM catalog.products
            WHERE id = ANY({allProductIds}) AND NOT is_archived
            """).ToDictionaryAsync(p => p.Id, ct);
        if (products.Count != allProductIds.Length)
            return Conflict("У документі є архівні або відсутні товари.");

        var supplierIds = input.Lines.Select(l => l.SupplierPartnerId).Distinct().ToArray();
        var suppliers = await db.Database.SqlQuery<PartnerLookupRow>($"""
            SELECT id, title, source_id
            FROM accounting.partners
            WHERE id = ANY({supplierIds}) AND merged_into IS NULL
            """).ToDictionaryAsync(p => p.Id, ct);
        if (suppliers.Count != supplierIds.Length)
            return Invalid("Одного з вибраних постачальників не знайдено або картку об’єднано.");

        var lockConflict = await StockPosting.LockAsync(
            db, reservations, doc.OrgId, doc.StoreId, allProductIds, doc.Day,
            "Дата накладної передує початковому залишку на цьому складі.", ct);
        if (lockConflict != null) return Conflict(lockConflict);

        var currentWh = await StockPosting.QuantitiesAsync(db, doc.OrgId, doc.StoreId, allProductIds, ct);
        var reservedWh = await StockPosting.ReservedAsync(db, doc.OrgId, doc.StoreId, allProductIds, ct);
        var dropshipTotalsByProduct = input.Lines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(x => x.DropshipQty));

        foreach (var outLine in outLines)
        {
            var before = currentWh.GetValueOrDefault(outLine.ProductId);
            var reserved = reservedWh.GetValueOrDefault(outLine.ProductId);
            var availableBefore = Math.Max(0m, before - reserved);
            var added = dropshipTotalsByProduct.GetValueOrDefault(outLine.ProductId);
            var after = before + added - outLine.Quantity;
            if (after < reserved)
                return Conflict($"Навіть із урахуванням дропшипінгу ({added:0.###}) не вистачає вільного залишку товару «{outLine.Title}» на складі. Доступно {availableBefore:0.###}, потрібно {outLine.Quantity:0.###}.");
        }

        // 1. Create and post one paired Dropship Incoming Invoice per supplier.
        var createdReceipts = new List<DropshipCreatedReceiptDto>();
        var totalSynced = 0;
        var supplierGroups = input.Lines
            .GroupBy(l => l.SupplierPartnerId)
            .OrderBy(g => suppliers[g.Key].Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Key)
            .ToList();
        var idx = 0;

        foreach (var group in supplierGroups)
        {
            idx++;
            var supplier = suppliers[group.Key];
            var receiptId = Guid.CreateVersion7();
            var receiptNumber = supplierGroups.Count == 1
                ? $"ДР-{doc.Number}"
                : $"ДР-{doc.Number}-{idx}";
            if (receiptNumber.Length > 80) receiptNumber = receiptNumber[..80];

            var receiptLines = group.Select(l => new NewLine(l.ProductId, l.DropshipQty, l.PurchasePrice)).ToList();
            var draftPayload = new NewDraft(
                receiptId,
                supplier.Id,
                "in",
                receiptNumber,
                doc.Day,
                doc.OrgId.ToString(),
                doc.StoreId.ToString(),
                receiptLines);

            var positions = receiptLines.Select(l => new
            {
                product = new { id = l.ProductId, title = products[l.ProductId].Name, sku = products[l.ProductId].Sku },
                store = new { external_id = doc.StoreId.ToString(), title = doc.Store },
                quantity = l.Quantity,
                price = l.Price,
                total = decimal.Round(l.Quantity * l.Price, 2, MidpointRounding.AwayFromZero),
            }).ToList();

            var receiptTotal = positions.Sum(p => p.total);
            var receiptDetails = JsonSerializer.Serialize(new
            {
                origin = "console",
                request = draftPayload,
                products = positions,
                linkUnlinkedToShop = false,
                dropship = new
                {
                    role = "incoming",
                    outgoingDocumentId = doc.Id,
                    outgoingNumber = doc.Number,
                    trackingNumber = tracking,
                    comment,
                },
            });

            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    organization_id, organization, store_ids, partner_ref, partner_title,
                    currency, total, parent_ref, parent_kind, details,
                    native_partner_id, native_org_id, native_store_id)
                VALUES (
                    {receiptId}, 'polivalko-native', {receiptId.ToString()}, 'invoice', 'in', {receiptNumber}, {doc.Day}, 'posted',
                    {doc.OrgId.ToString()}, {doc.Organization}, ARRAY[{doc.StoreId.ToString()}], {supplier.SourceId}, {supplier.Title},
                    'UAH', {receiptTotal}, {doc.Id.ToString()}, 'out', {receiptDetails}::jsonb,
                    {supplier.Id}, {doc.OrgId}, {doc.StoreId})
                """, ct);

            var rProductIds = receiptLines.Select(l => l.ProductId).ToArray();
            var rDeltas = receiptLines.Select(l => l.Quantity).ToArray();
            var (inApplied, inSynced) = await StockPosting.ApplyAsync(db, receiptId, doc.OrgId, doc.StoreId, rProductIds, rDeltas, ct);
            if (!inApplied)
                return Conflict(StockPosting.ShopConflict);
            totalSynced += inSynced;

            // Decrement supplier offer stock where tracked in supplier_offers and record exact decremented amounts for lossless unpost.
            var reqByProduct = receiptLines
                .GroupBy(l => l.ProductId)
                .OrderBy(g => g.Key)
                .Select(g => (ProductId: g.Key, Qty: g.Sum(x => x.Quantity)))
                .ToList();
            var reqProductIds = reqByProduct.Select(x => x.ProductId).ToArray();
            var lockedOffers = (await db.Database.SqlQuery<SupplierOfferStockLockRow>($"""
                SELECT product_id, stock_quantity
                FROM accounting.supplier_offers
                WHERE partner_id = {supplier.Id} AND product_id = ANY({reqProductIds})
                ORDER BY product_id
                FOR UPDATE
                """).ToListAsync(ct)).ToDictionary(x => x.ProductId, x => x.StockQuantity);

            var supplierStockDecrements = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var decIds = new List<Guid>(lockedOffers.Count);
            var decQtys = new List<decimal>(lockedOffers.Count);
            foreach (var (productId, reqQty) in reqByProduct)
            {
                if (lockedOffers.TryGetValue(productId, out var available) && available > 0m)
                {
                    var decremented = Math.Min(available, reqQty);
                    if (decremented > 0m)
                    {
                        decIds.Add(productId);
                        decQtys.Add(decremented);
                        supplierStockDecrements[productId.ToString("D")] = decremented;
                    }
                }
            }

            if (decIds.Count > 0)
            {
                var decIdsArr = decIds.ToArray();
                var decQtysArr = decQtys.ToArray();
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.supplier_offers so
                    SET stock_quantity = GREATEST(0, so.stock_quantity - u.dec),
                        updated_at = now()
                    FROM unnest({decIdsArr}, {decQtysArr}) AS u(product_id, dec)
                    WHERE so.partner_id = {supplier.Id} AND so.product_id = u.product_id
                    """, ct);
            }
            var decrementsJson = JsonSerializer.Serialize(supplierStockDecrements);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE accounting.documents
                SET details = jsonb_set(details, ARRAY['dropship','supplierStockDecrements'], {decrementsJson}::jsonb, true)
                WHERE id = {receiptId}
                """, ct);

            createdReceipts.Add(new DropshipCreatedReceiptDto(receiptId, receiptNumber, supplier.Id, supplier.Title, receiptTotal));
            audit.Record("accounting.dropship_incoming_posted", "AccountingDocument", receiptId.ToString(), new
            {
                outgoingDocumentId = doc.Id,
                supplierPartnerId = supplier.Id,
                total = receiptTotal,
                trackingNumber = tracking,
            });
        }

        // 2. Post the outgoing invoice (deducting full outgoing quantities; net warehouse delta = +(dropship) - (outgoing)).
        var outProductIds = outLines.Select(l => l.ProductId).ToArray();
        var outDeltas = outLines.Select(l => -l.Quantity).ToArray();
        var (outApplied, outSynced) = await StockPosting.ApplyAsync(db, doc.Id, doc.OrgId, doc.StoreId, outProductIds, outDeltas, ct);
        if (!outApplied)
            return Conflict(StockPosting.ShopConflict);
        totalSynced += outSynced;

        var totalDropshipCost = createdReceipts.Sum(r => r.Total);
        var outgoingDropshipMeta = JsonSerializer.Serialize(new
        {
            role = "outgoing",
            trackingNumber = tracking,
            comment,
            totalDropshipCost,
            incomingDocuments = createdReceipts.Select(r => new
            {
                id = r.Id,
                number = r.Number,
                supplierPartnerId = r.SupplierPartnerId,
                supplierTitle = r.SupplierTitle,
                total = r.Total,
            }),
        });

        await db.Database.ExecuteSqlAsync($"""
            UPDATE accounting.documents
            SET status = 'posted',
                details = details || jsonb_build_object('dropship', {outgoingDropshipMeta}::jsonb)
            WHERE id = {doc.Id}
            """, ct);

        if (totalSynced > 0 || createdReceipts.Count > 0)
            outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = false });

        audit.Record("accounting.dropship_outgoing_posted", "AccountingDocument", doc.Id.ToString(), new
        {
            outgoingNumber = doc.Number,
            trackingNumber = tracking,
            totalDropshipCost,
            incomingCount = createdReceipts.Count,
            incomingIds = createdReceipts.Select(r => r.Id).ToArray(),
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        if (totalSynced > 0 || createdReceipts.Count > 0)
        {
            await storefront.InvalidateAsync(
                [StorefrontTags.Catalog, StorefrontTags.Products, StorefrontTags.Collections, StorefrontTags.Stock],
                ct);
        }

        return Results.Ok(new PostDropshipResultDto(
            doc.Id,
            doc.Number,
            tracking,
            totalDropshipCost,
            createdReceipts));
    }

    private static IResult Invalid(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["dropship"] = [message] });

    private static IResult Conflict(string detail) =>
        Results.Problem(detail: detail, statusCode: StatusCodes.Status409Conflict);
}
