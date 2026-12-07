using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Accounting;

public sealed record CrossdockPurchaseLineRequest(
    Guid ProductId,
    decimal Quantity,
    decimal? PurchasePrice = null);

public sealed record CreateCrossdockPurchaseDraftRequest(
    Guid SupplierPartnerId,
    Guid? OrderId = null,
    List<Guid>? OrderIds = null,
    string? OrderNumber = null,
    List<string>? OrderNumbers = null,
    Guid? StoreId = null,
    Guid? OrgId = null,
    List<CrossdockPurchaseLineRequest>? Lines = null);

public sealed record CrossdockPurchaseDraftDto(
    Guid Id,
    string Number,
    Guid SupplierPartnerId,
    string SupplierTitle,
    Guid OrgId,
    Guid StoreId,
    decimal Total,
    List<Guid> OrderIds,
    List<string> OrderNumbers);

public sealed record CrossdockLinkedDocumentDto(
    Guid Id,
    string Number,
    DateOnly? Day,
    string Status,
    Guid? SupplierPartnerId,
    string? SupplierTitle,
    decimal? Total);

internal static class CrossdockWorkflow
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/crossdock/purchase-draft", CreatePurchaseDraft)
            .RequirePermission(PermissionKeys.AccountingEdit)
            .WithName("ConsoleCreateCrossdockPurchaseDraft")
            .Produces<CrossdockPurchaseDraftDto>();

        group.MapGet("/crossdock/orders/{orderNumber}/documents", ListOrderCrossdockDocuments)
            .WithName("ConsoleListOrderCrossdockDocuments")
            .Produces<List<CrossdockLinkedDocumentDto>>();
    }

    private sealed record PartnerLookupRow(Guid Id, string Title, string SourceId);
    private sealed record OrderLookupRow(Guid Id, string Number);
    private sealed record OrderShortageRow(Guid ProductId, decimal Quantity);
    private sealed record SupplierPriceRow(Guid ProductId, decimal PurchasePrice, bool IsDisabled);
    private sealed record LastCostRow(Guid ProductId, decimal Price);
    private sealed record WarehousePairRow(Guid OrgId, Guid StoreId);

    private static async Task<IResult> ListOrderCrossdockDocuments(
        string orderNumber,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var trimmed = (orderNumber ?? "").Trim();
        if (trimmed.Length is 0 or > 40) return Results.Ok(new List<CrossdockLinkedDocumentDto>());

        var order = await db.Database.SqlQuery<OrderLookupRow>($"""
            SELECT id, number
            FROM ordering.orders
            WHERE lower(number) = lower({trimmed})
            """).SingleOrDefaultAsync(ct);
        if (order is null) return Results.Ok(new List<CrossdockLinkedDocumentDto>());

        var orderIdText = order.Id.ToString();
        var docs = await db.Database.SqlQuery<CrossdockLinkedDocumentDto>($"""
            SELECT d.id,
                   coalesce(nullif(d.number, ''), d.source_id) AS number,
                   d.day,
                   coalesce(d.status, 'draft') AS status,
                   d.native_partner_id AS supplier_partner_id,
                   d.partner_title AS supplier_title,
                   d.total
            FROM accounting.documents d
            WHERE d.source_account = 'polivalko-native'
              AND d.entity_type = 'invoice'
              AND d.kind = 'in'
              AND jsonb_typeof(d.details->'crossdockOrderIds') = 'array'
              AND EXISTS (
                  SELECT 1
                  FROM jsonb_array_elements_text(d.details->'crossdockOrderIds') AS oid
                  WHERE lower(oid) = lower({orderIdText})
              )
            ORDER BY d.day DESC NULLS LAST, d.id DESC
            """).ToListAsync(ct);

        return Results.Ok(docs);
    }

    private static async Task<IResult> CreatePurchaseDraft(
        CreateCrossdockPurchaseDraftRequest input,
        PoliValkoDbContext db,
        ICatalogWarehouseSource warehouseSources,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (input.SupplierPartnerId == Guid.Empty)
            return Invalid("Оберіть постачальника для закупівлі.");

        var supplier = await db.Database.SqlQuery<PartnerLookupRow>($"""
            SELECT id, title, source_id
            FROM accounting.partners
            WHERE id = {input.SupplierPartnerId} AND merged_into IS NULL
            """).SingleOrDefaultAsync(ct);
        if (supplier is null)
            return Invalid("Постачальника не знайдено або картку об’єднано.");

        var requestedIds = new HashSet<Guid>();
        if (input.OrderId is { } singleId && singleId != Guid.Empty) requestedIds.Add(singleId);
        if (input.OrderIds is not null)
        {
            foreach (var oid in input.OrderIds)
            {
                if (oid != Guid.Empty) requestedIds.Add(oid);
            }
        }

        var requestedNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(input.OrderNumber)) requestedNumbers.Add(input.OrderNumber.Trim());
        if (input.OrderNumbers is not null)
        {
            foreach (var num in input.OrderNumbers)
            {
                if (!string.IsNullOrWhiteSpace(num)) requestedNumbers.Add(num.Trim());
            }
        }

        if (requestedIds.Count + requestedNumbers.Count > 100)
            return Invalid("Можна прив’язати не більше 100 замовлень до однієї закупівлі.");

        var resolvedOrders = new List<OrderLookupRow>();
        if (requestedIds.Count > 0 || requestedNumbers.Count > 0)
        {
            var idArray = requestedIds.ToArray();
            var lowerNumbers = requestedNumbers.Select(n => n.ToLowerInvariant()).ToArray();
            resolvedOrders = await db.Database.SqlQuery<OrderLookupRow>($"""
                SELECT id, number
                FROM ordering.orders
                WHERE id = ANY({idArray})
                   OR lower(number) = ANY({lowerNumbers})
                ORDER BY created_at, id
                """).ToListAsync(ct);

            var foundIds = resolvedOrders.Select(o => o.Id).ToHashSet();
            var foundNumbers = resolvedOrders.Select(o => o.Number).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (requestedIds.Any(id => !foundIds.Contains(id)) || requestedNumbers.Any(n => !foundNumbers.Contains(n)))
            {
                return Invalid("Одне або кілька вибраних замовлень не знайдено.");
            }
        }

        var orderIds = resolvedOrders.Select(o => o.Id).ToList();
        var orderNumbers = resolvedOrders.Select(o => o.Number).ToList();

        List<(Guid ProductId, decimal Quantity, decimal? ExplicitPrice)> rawLines;
        if (input.Lines is { Count: > 0 })
        {
            if (input.Lines.Count > 250)
                return Invalid("У накладній може бути не більше 250 позицій.");

            foreach (var l in input.Lines)
            {
                if (l is null || l.ProductId == Guid.Empty)
                    return Invalid("Вкажіть товар для кожного рядка закупівлі.");
                if (l.Quantity is <= 0 or > 1_000_000 || decimal.Round(l.Quantity, 3) != l.Quantity)
                    return Invalid("Кількість має бути більшою за 0, до тисячних.");
                if (l.PurchasePrice is { } pp && (pp < 0 || pp > 100_000_000 || decimal.Round(pp, 2) != pp))
                    return Invalid("Закупівельна ціна має бути від 0 до копійки.");
            }

            rawLines = input.Lines
                .GroupBy(l => l.ProductId)
                .Select(g => (
                    ProductId: g.Key,
                    Quantity: g.Sum(x => x.Quantity),
                    ExplicitPrice: g.LastOrDefault(x => x.PurchasePrice.HasValue)?.PurchasePrice))
                .ToList();
        }
        else
        {
            if (orderIds.Count == 0)
                return Invalid("Вкажіть товарні позиції або виберіть замовлення з дефіцитом.");

            var orderIdsArray = orderIds.ToArray();
            var shortages = await db.Database.SqlQuery<OrderShortageRow>($"""
                SELECT r.product_id, sum(r.shortage_quantity)::numeric AS quantity
                FROM catalog.stock_reservations r
                WHERE r.order_id = ANY({orderIdsArray})
                  AND NOT r.released
                  AND NOT r.consumed
                  AND r.shortage_quantity > 0
                GROUP BY r.product_id
                ORDER BY r.product_id
                """).ToListAsync(ct);

            if (shortages.Count == 0)
                return Conflict("У вибраних замовленнях немає непокритого дефіциту під дозабір.");

            var shortageProductIds = shortages.Select(s => s.ProductId).ToArray();
            var offeredBySupplier = (await db.Database.SqlQuery<Guid>($"""
                SELECT product_id AS "Value"
                FROM accounting.supplier_offers
                WHERE partner_id = {supplier.Id}
                  AND NOT is_disabled
                  AND product_id = ANY({shortageProductIds})
                """).ToListAsync(ct)).ToHashSet();

            var filtered = offeredBySupplier.Count > 0
                ? shortages.Where(s => offeredBySupplier.Contains(s.ProductId)).ToList()
                : shortages;

            rawLines = filtered
                .Select(s => (s.ProductId, s.Quantity, ExplicitPrice: (decimal?)null))
                .ToList();
        }

        var productIds = rawLines.Select(l => l.ProductId).Distinct().ToArray();
        var products = await db.Database.SqlQuery<ProductReference>($"""
            SELECT id, coalesce(nullif(display_name, ''), name) AS name, sku
            FROM catalog.products
            WHERE id = ANY({productIds}) AND NOT is_archived
            """).ToDictionaryAsync(p => p.Id, ct);
        if (products.Count != productIds.Length)
            return Invalid("Один із товарів не знайдено або перенесено до архіву.");

        var offerPrices = await db.Database.SqlQuery<SupplierPriceRow>($"""
            SELECT product_id, purchase_price, is_disabled
            FROM accounting.supplier_offers
            WHERE partner_id = {supplier.Id} AND NOT is_disabled AND product_id = ANY({productIds})
            """).ToDictionaryAsync(r => r.ProductId, ct);

        var lastCosts = await db.Database.SqlQuery<LastCostRow>($"""
            SELECT product_id, price
            FROM accounting.product_last_costs
            WHERE product_id = ANY({productIds})
            """).ToDictionaryAsync(r => r.ProductId, r => r.Price, ct);

        var (resolvedOrgId, resolvedStoreId) = await ResolveWarehouseAsync(
            db,
            warehouseSources,
            input.OrgId,
            input.StoreId,
            orderIds,
            productIds,
            ct);

        if (resolvedOrgId is not { } orgId || resolvedStoreId is not { } storeId)
            return Invalid("Вкажіть організацію та склад для закупівлі або налаштуйте основний склад вітрини.");

        var org = await AccountingEntry.Organizations(db).SingleOrDefaultAsync(x => x.Id == orgId.ToString(), ct);
        var store = await AccountingEntry.Stores(db).SingleOrDefaultAsync(x => x.Id == storeId.ToString(), ct);
        if (org is null || store is null)
            return Invalid("Організацію або склад не знайдено.");

        var newLines = rawLines.Select(l =>
        {
            decimal price;
            if (l.ExplicitPrice is { } explicitPrice)
            {
                price = explicitPrice;
            }
            else if (offerPrices.TryGetValue(l.ProductId, out var offer) && offer.PurchasePrice > 0m)
            {
                price = offer.PurchasePrice;
            }
            else if (lastCosts.TryGetValue(l.ProductId, out var lastCost) && lastCost > 0m)
            {
                price = lastCost;
            }
            else
            {
                price = 0m;
            }

            return new NewLine(
                l.ProductId,
                decimal.Round(l.Quantity, 3, MidpointRounding.AwayFromZero),
                decimal.Round(price, 2, MidpointRounding.AwayFromZero));
        }).ToList();

        var day = KyivTime.Today(time);
        var draftId = Guid.CreateVersion7();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var number = await BuildUniqueReceiptNumberAsync(db, orgId, day, draftId, orderNumbers, ct);

        var draftPayload = new NewDraft(
            draftId,
            supplier.Id,
            "in",
            number,
            day,
            org.Id,
            store.Id,
            newLines);

        var positions = newLines.Select(l => new
        {
            product = new { id = l.ProductId, title = products[l.ProductId].Name, sku = products[l.ProductId].Sku },
            store = new { external_id = store.Id, title = store.Title },
            quantity = l.Quantity,
            price = l.Price,
            total = decimal.Round(l.Quantity * l.Price, 2, MidpointRounding.AwayFromZero),
        }).ToList();

        var total = positions.Sum(p => p.total);
        var details = JsonSerializer.Serialize(new
        {
            origin = "console",
            request = draftPayload,
            products = positions,
            crossdockOrderIds = orderIds,
            crossdockOrderNumbers = orderNumbers,
        });

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.documents(
                id, source_account, source_id, entity_type, kind, number, day, status,
                organization_id, organization, store_ids, partner_ref, partner_title,
                currency, total, details, native_partner_id, native_org_id, native_store_id)
            VALUES (
                {draftId}, 'polivalko-native', {draftId.ToString()}, 'invoice', 'in', {number}, {day}, 'draft',
                {org.Id}, {org.Title}, ARRAY[{store.Id}], {supplier.SourceId}, {supplier.Title},
                'UAH', {total}, {details}::jsonb, {supplier.Id}, {orgId}, {storeId})
            """, ct);

        audit.Record("accounting.crossdock_purchase_draft_created", "AccountingDocument", draftId.ToString(), new
        {
            number,
            supplierPartnerId = supplier.Id,
            orgId,
            storeId,
            total,
            orderIds,
            orderNumbers,
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Results.Ok(new CrossdockPurchaseDraftDto(
            draftId,
            number,
            supplier.Id,
            supplier.Title,
            orgId,
            storeId,
            total,
            orderIds,
            orderNumbers));
    }

    internal static async Task<int> AllocateIncomingStockAsync(
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        Guid? documentId,
        IReadOnlyCollection<Guid> postedProductIds,
        CancellationToken ct)
    {
        if (postedProductIds.Count == 0) return 0;

        List<Guid>? crossdockOrderIds = null;
        if (documentId is { } docId && docId != Guid.Empty)
        {
            var json = await db.Database.SqlQuery<string?>(
                $"SELECT (details->'crossdockOrderIds')::text AS \"Value\" FROM accounting.documents WHERE id = {docId}")
                .SingleOrDefaultAsync(ct);
            crossdockOrderIds = ParseCrossdockOrderIds(json);
        }

        var allocated = 0;
        if (crossdockOrderIds is { Count: > 0 })
        {
            var targeted = await reservations.AllocateShortageAsync(crossdockOrderIds, postedProductIds, ct);
            allocated += targeted.Count;
        }

        var fifo = await reservations.AllocateShortageAsync(null, postedProductIds, ct);
        allocated += fifo.Count;
        return allocated;
    }

    private static List<Guid>? ParseCrossdockOrderIds(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var list = new List<Guid>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.String && Guid.TryParse(el.GetString(), out var g) && g != Guid.Empty)
                {
                    list.Add(g);
                }
            }
            return list.Count > 0 ? list.Distinct().ToList() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<(Guid? OrgId, Guid? StoreId)> ResolveWarehouseAsync(
        PoliValkoDbContext db,
        ICatalogWarehouseSource warehouseSources,
        Guid? requestedOrgId,
        Guid? requestedStoreId,
        IReadOnlyCollection<Guid> orderIds,
        Guid[] productIds,
        CancellationToken ct)
    {
        var orgId = requestedOrgId is { } ro && ro != Guid.Empty ? ro : (Guid?)null;
        var storeId = requestedStoreId is { } rs && rs != Guid.Empty ? rs : (Guid?)null;
        if (orgId.HasValue && storeId.HasValue)
        {
            return (orgId, storeId);
        }

        if (orderIds.Count > 0)
        {
            var orderArray = orderIds.ToArray();
            var fromReservations = await db.Database.SqlQuery<WarehousePairRow>($"""
                SELECT warehouse_org_id AS org_id, warehouse_store_id AS store_id
                FROM catalog.stock_reservations
                WHERE order_id = ANY({orderArray})
                  AND warehouse_org_id IS NOT NULL
                  AND warehouse_store_id IS NOT NULL
                GROUP BY warehouse_org_id, warehouse_store_id
                ORDER BY count(*) DESC, warehouse_org_id, warehouse_store_id
                LIMIT 1
                """).SingleOrDefaultAsync(ct);
            if (fromReservations is not null)
            {
                orgId ??= fromReservations.OrgId;
                storeId ??= fromReservations.StoreId;
                if (orgId.HasValue && storeId.HasValue) return (orgId, storeId);
            }
        }

        if (productIds.Length > 0)
        {
            var fromProducts = await db.Database.SqlQuery<WarehousePairRow>($"""
                SELECT warehouse_org_id AS org_id, warehouse_store_id AS store_id
                FROM catalog.product_stock
                WHERE product_id = ANY({productIds})
                  AND warehouse_org_id IS NOT NULL
                  AND warehouse_store_id IS NOT NULL
                GROUP BY warehouse_org_id, warehouse_store_id
                ORDER BY count(*) DESC, warehouse_org_id, warehouse_store_id
                LIMIT 1
                """).SingleOrDefaultAsync(ct);
            if (fromProducts is not null)
            {
                orgId ??= fromProducts.OrgId;
                storeId ??= fromProducts.StoreId;
                if (orgId.HasValue && storeId.HasValue) return (orgId, storeId);
            }
        }

        var defaultWh = await warehouseSources.GetDefaultWarehouseAsync(ct);
        if (defaultWh is not null)
        {
            orgId ??= defaultWh.OrgId;
            storeId ??= defaultWh.StoreId;
            if (orgId.HasValue && storeId.HasValue) return (orgId, storeId);
        }

        if (!orgId.HasValue)
        {
            var orgs = await AccountingEntry.Organizations(db).Take(2).ToListAsync(ct);
            if (orgs.Count == 1 && Guid.TryParse(orgs[0].Id, out var singleOrg))
                orgId = singleOrg;
        }

        if (!storeId.HasValue)
        {
            var stores = await AccountingEntry.Stores(db).Take(2).ToListAsync(ct);
            if (stores.Count == 1 && Guid.TryParse(stores[0].Id, out var singleStore))
                storeId = singleStore;
        }

        return (orgId, storeId);
    }

    private static async Task<string> BuildUniqueReceiptNumberAsync(
        PoliValkoDbContext db,
        Guid orgId,
        DateOnly day,
        Guid draftId,
        IReadOnlyList<string> orderNumbers,
        CancellationToken ct)
    {
        var baseNum = orderNumbers.Count switch
        {
            1 => $"РН-{orderNumbers[0]}",
            > 1 => $"РН-{orderNumbers[0]}+{orderNumbers.Count - 1}",
            _ => $"РН-{day:yyyyMMdd}-{draftId.ToString("N")[..6].ToUpperInvariant()}",
        };
        if (baseNum.Length > 72) baseNum = baseNum[..72];

        for (var attempt = 1; attempt <= 50; attempt++)
        {
            var candidate = attempt == 1 ? baseNum : $"{baseNum}-{attempt}";
            var exists = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value"
                FROM accounting.documents
                WHERE native_org_id = {orgId}
                  AND entity_type = 'invoice'
                  AND kind = 'in'
                  AND lower(btrim(coalesce(number, ''))) = lower({candidate})
                LIMIT 1
                """).AnyAsync(ct);
            if (!exists) return candidate;
        }

        return $"РН-{draftId.ToString("N")[..8].ToUpperInvariant()}";
    }

    private static IResult Invalid(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["crossdock"] = [message] });

    private static IResult Conflict(string detail) =>
        Results.Problem(detail: detail, statusCode: StatusCodes.Status409Conflict);
}
