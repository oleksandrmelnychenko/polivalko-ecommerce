using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog.Features.Pricing;

internal sealed class CatalogReservations(PoliValkoDbContext db, TimeProvider time, IOutbox outbox) : ICatalogReservations
{
    public async Task LockAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Stock reservations require a transaction.");
        // Stable ordering prevents deadlocks between overlapping, multi-product checkouts.
        var ids = productIds.Distinct().ToArray();
        if (ids.Length == 0) return;
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(913702114)", ct);
        await db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM catalog.product_stock WHERE product_id = ANY({ids})
              OR product_id IN (SELECT part_id FROM catalog.bundle_parts WHERE bundle_id = ANY({ids}))
            ORDER BY product_id FOR UPDATE
            """, ct);
    }

    public async Task ReserveAsync(Guid orderId, IReadOnlyDictionary<Guid, int> quantities, CancellationToken ct) =>
        await ReserveSplitAsync(orderId, quantities, ct);

    public async Task<IReadOnlyList<OrderProductReservationDto>> ReserveSplitAsync(
        Guid orderId,
        IReadOnlyDictionary<Guid, int> quantities,
        CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Stock reservations require a transaction.");

        quantities = await BundleParts.ExpandAsync(db, quantities, ct);
        var requested = quantities.Where(q => q.Value > 0).OrderBy(q => q.Key).ToList();
        if (requested.Count == 0) return [];

        var ids = requested.Select(q => q.Key).ToArray();
        var sources = await db.Set<ProductStock>()
            .AsNoTracking()
            .Where(s => ids.Contains(s.ProductId))
            .Select(s => new
            {
                s.ProductId,
                s.Quantity,
                s.ReservedQuantity,
                s.WarehouseOrgId,
                s.WarehouseStoreId,
            })
            .ToDictionaryAsync(s => s.ProductId, ct);

        var now = time.GetUtcNow();
        var results = new List<OrderProductReservationDto>(requested.Count);
        foreach (var (id, requestedQty) in requested)
        {
            if (!sources.TryGetValue(id, out var source))
            {
                throw new InvalidOperationException("Availability must be validated under the stock lock.");
            }

            var ownFree = (int)Math.Clamp(Math.Floor(source.Quantity - source.ReservedQuantity), 0m, int.MaxValue);
            var warehouseQty = Math.Min(requestedQty, ownFree);
            var shortageQty = requestedQty - warehouseQty;

            if (warehouseQty > 0)
            {
                var changed = await db.Set<ProductStock>()
                    .Where(s => s.ProductId == id && s.Quantity - s.ReservedQuantity >= warehouseQty)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.ReservedQuantity, p => p.ReservedQuantity + warehouseQty), ct);
                if (changed != 1) throw new InvalidOperationException("Availability must be validated under the stock lock.");
            }

            db.Add(new StockReservation
            {
                OrderId = orderId,
                ProductId = id,
                Quantity = warehouseQty,
                ShortageQuantity = shortageQty,
                CreatedAt = now,
                WarehouseOrgId = source.WarehouseOrgId,
                WarehouseStoreId = source.WarehouseStoreId,
            });

            results.Add(new OrderProductReservationDto(
                orderId,
                id,
                warehouseQty,
                shortageQty,
                Consumed: false,
                Released: false,
                source.WarehouseOrgId,
                source.WarehouseStoreId));
        }

        outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = true });
        return results;
    }

    public async Task AdjustReservationAsync(Guid orderId, IReadOnlyDictionary<Guid, int> newQuantities, CancellationToken ct)
    {
        var existingRows = await db.Set<StockReservation>()
            .Where(r => r.OrderId == orderId)
            .ToListAsync(ct);
        var byProduct = existingRows.ToDictionary(r => r.ProductId);
        await LockAsync(byProduct.Keys.Union(newQuantities.Keys).ToArray(), ct);
        newQuantities = await BundleParts.ExpandAsync(db, newQuantities, ct,
            alreadyHeld: existingRows.Where(r => !r.Consumed && !r.Released).ToDictionary(r => r.ProductId, r => r.Quantity));
        var allIds = byProduct.Keys.Union(newQuantities.Keys).Distinct().OrderBy(id => id).ToArray();
        if (allIds.Length == 0) return;


        var sources = await db.Set<ProductStock>()
            .AsNoTracking()
            .Where(s => allIds.Contains(s.ProductId))
            .Select(s => new
            {
                s.ProductId,
                s.Quantity,
                s.ReservedQuantity,
                s.WarehouseOrgId,
                s.WarehouseStoreId,
            })
            .ToDictionaryAsync(s => s.ProductId, ct);

        var changedAny = false;
        foreach (var productId in allIds)
        {
            var hasExisting = byProduct.TryGetValue(productId, out var row);
            if (hasExisting && row!.Consumed)
            {
                throw new InvalidOperationException("Не можна змінювати резерв після відвантаження товару.");
            }

            if (!sources.TryGetValue(productId, out var src))
            {
                throw new InvalidOperationException("Товар не знайдено у залишках каталогу.");
            }

            var ownFree = (int)Math.Clamp(Math.Floor(src.Quantity - src.ReservedQuantity), 0m, int.MaxValue);
            var oldWarehouse = hasExisting && !row!.Released ? row.Quantity : 0;
            var oldShortage = hasExisting && !row!.Released ? row.ShortageQuantity : 0;
            var targetTotal = newQuantities.TryGetValue(productId, out var q) && q > 0 ? q : 0;

            var maxWarehouseForOrder = oldWarehouse + ownFree;
            var newWarehouse = Math.Min(targetTotal, maxWarehouseForOrder);
            var newShortage = targetTotal - newWarehouse;
            var warehouseDelta = newWarehouse - oldWarehouse;
            var targetReleased = targetTotal == 0;

            if (warehouseDelta == 0
                && newShortage == oldShortage
                && (!hasExisting ? targetTotal == 0 : row!.Released == targetReleased))
            {
                continue;
            }

            changedAny = true;
            if (warehouseDelta > 0)
            {
                var updated = await db.Set<ProductStock>()
                    .Where(s => s.ProductId == productId && s.Quantity - s.ReservedQuantity >= warehouseDelta)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.ReservedQuantity, p => p.ReservedQuantity + warehouseDelta), ct);
                if (updated != 1) throw new StockShortageException("Недостатньо вільного залишку для збільшення кількості товару.");
            }
            else if (warehouseDelta < 0)
            {
                var release = -warehouseDelta;
                await db.Set<ProductStock>()
                    .Where(s => s.ProductId == productId)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.ReservedQuantity, p => p.ReservedQuantity >= release ? p.ReservedQuantity - release : 0m), ct);
            }

            if (hasExisting)
            {
                if (oldWarehouse == 0 && newWarehouse > 0)
                {
                    row!.WarehouseOrgId = src.WarehouseOrgId;
                    row.WarehouseStoreId = src.WarehouseStoreId;
                }

                row!.Quantity = newWarehouse;
                row.ShortageQuantity = newShortage;
                row.Released = targetReleased;
            }
            else if (targetTotal > 0)
            {
                db.Add(new StockReservation
                {
                    OrderId = orderId,
                    ProductId = productId,
                    Quantity = newWarehouse,
                    ShortageQuantity = newShortage,
                    CreatedAt = time.GetUtcNow(),
                    WarehouseOrgId = src.WarehouseOrgId,
                    WarehouseStoreId = src.WarehouseStoreId,
                });
            }
        }

        if (changedAny) outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = true });
    }

    public async Task ReleaseAsync(Guid orderId, CancellationToken ct)
    {
        var rows = await db.Set<StockReservation>().Where(r => r.OrderId == orderId && !r.Released && !r.Consumed).ToListAsync(ct);
        if (rows.Count == 0) return;

        await LockAsync(rows.Select(r => r.ProductId).ToArray(), ct);
        foreach (var row in rows.OrderBy(r => r.ProductId))
        {
            await db.Entry(row).ReloadAsync(ct);
            if (row.Released || row.Consumed) continue;
            if (row.Quantity > 0)
            {
                await db.Set<ProductStock>().Where(s => s.ProductId == row.ProductId)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.ReservedQuantity, p => p.ReservedQuantity >= row.Quantity ? p.ReservedQuantity - row.Quantity : 0m), ct);
            }
            row.ShortageQuantity = 0;
            row.Released = true;
        }
        outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = true });
    }

    public Task ReconcileFulfilledAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken ct) =>
        FulfillAsync(orderIds, true, ct);

    public Task ConsumeAsync(Guid orderId, CancellationToken ct) => FulfillAsync([orderId], false, ct);

    public async Task ApplyRefundAsync(Guid orderId, IReadOnlyDictionary<Guid, int> quantities, bool returnToStock, CancellationToken ct)
    {
        quantities = await BundleParts.ExpandAsync(db, quantities, ct, refund: true);
        var requestedIds = quantities.Where(q => q.Value > 0).Select(q => q.Key).ToArray();
        if (requestedIds.Length == 0) return;

        var candidateIds = await db.Set<StockReservation>().AsNoTracking()
            .Where(r => r.OrderId == orderId && requestedIds.Contains(r.ProductId) && (r.Quantity > 0 || r.ShortageQuantity > 0))
            .Select(r => r.ProductId)
            .Distinct()
            .ToArrayAsync(ct);
        if (candidateIds.Length == 0) return;

        await LockAsync(candidateIds, ct);
        var rows = await db.Set<StockReservation>().AsNoTracking()
            .Where(r => r.OrderId == orderId && candidateIds.Contains(r.ProductId) && (r.Quantity > 0 || r.ShortageQuantity > 0))
            .OrderBy(r => r.ProductId)
            .ToListAsync(ct);

        var posFulfilled = rows.Any(r => r.Consumed) && await IsPosFulfilledOrderAsync(orderId, ct);
        var availabilityChanged = false;

        foreach (var row in rows)
        {
            if (!quantities.TryGetValue(row.ProductId, out var requested) || requested <= 0) continue;

            if (!row.Consumed && !row.Released)
            {
                var shortageReduction = Math.Min(requested, row.ShortageQuantity);
                var newShortage = row.ShortageQuantity - shortageReduction;
                var remainingRequest = requested - shortageReduction;
                var warehouseReduction = Math.Min(remainingRequest, row.Quantity);
                var newWarehouse = row.Quantity - warehouseReduction;

                if (warehouseReduction > 0)
                {
                    await db.Set<ProductStock>().Where(s => s.ProductId == row.ProductId)
                        .ExecuteUpdateAsync(s => s.SetProperty(p => p.ReservedQuantity, p => p.ReservedQuantity >= warehouseReduction ? p.ReservedQuantity - warehouseReduction : 0m), ct);
                    availabilityChanged = true;
                }

                await db.Set<StockReservation>().Where(r => r.OrderId == row.OrderId && r.ProductId == row.ProductId)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(r => r.Quantity, newWarehouse)
                        .SetProperty(r => r.ShortageQuantity, newShortage)
                        .SetProperty(r => r.Released, newWarehouse == 0 && newShortage == 0), ct);
            }
            else if (row.Consumed && !posFulfilled)
            {
                // POS-fulfilled pickup orders manage physical stock via POS invoices and customerReturn documents.
                // For normal online orders, row.Quantity tracks shipped units not yet physically returned to stock,
                // so a non-restocking refund (while parcel is still in transit) preserves restock capacity for Cancelled(ReturnToStock=true).
                if (returnToStock)
                {
                    var delta = Math.Min(requested, row.Quantity);
                    var remaining = row.Quantity - delta;
                    await db.Set<StockReservation>().Where(r => r.OrderId == row.OrderId && r.ProductId == row.ProductId)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(r => r.Quantity, remaining)
                            .SetProperty(r => r.ShortageQuantity, 0), ct);
                    if (delta > 0)
                    {
                        await RestoreStockAsync(row, delta, ct);
                        availabilityChanged = true;
                    }
                }
            }
        }

        if (availabilityChanged) outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = true });
    }

    public async Task RestockAsync(Guid orderId, CancellationToken ct)
    {
        if (await IsPosFulfilledOrderAsync(orderId, ct))
        {
            return;
        }

        var candidateIds = await db.Set<StockReservation>().AsNoTracking()
            .Where(r => r.OrderId == orderId && r.Consumed && r.Quantity > 0)
            .Select(r => r.ProductId)
            .Distinct()
            .ToArrayAsync(ct);
        if (candidateIds.Length == 0) return;

        await LockAsync(candidateIds, ct);
        var rows = await db.Set<StockReservation>().AsNoTracking()
            .Where(r => r.OrderId == orderId && r.Consumed && r.Quantity > 0)
            .OrderBy(r => r.ProductId)
            .ToListAsync(ct);
        if (rows.Count == 0) return;

        foreach (var row in rows)
        {
            await RestoreStockAsync(row, row.Quantity, ct);
            await db.Set<StockReservation>().Where(r => r.OrderId == row.OrderId && r.ProductId == row.ProductId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Quantity, 0)
                    .SetProperty(r => r.ShortageQuantity, 0), ct);
        }

        outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = true });
    }

    public async Task<IReadOnlyList<ShortageAllocationItemDto>> AllocateShortageAsync(
        IReadOnlyCollection<Guid>? orderIds,
        IReadOnlyCollection<Guid>? productIds,
        CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Stock reservations require a transaction.");
        if (orderIds is { Count: 0 } || productIds is { Count: 0 }) return [];

        var filterOrders = orderIds?.Distinct().ToArray();
        var filterProducts = productIds?.Distinct().ToArray();

        var candidateQuery = db.Set<StockReservation>()
            .AsNoTracking()
            .Where(r => !r.Released && !r.Consumed && r.ShortageQuantity > 0);
        if (filterOrders is not null) candidateQuery = candidateQuery.Where(r => filterOrders.Contains(r.OrderId));
        if (filterProducts is not null) candidateQuery = candidateQuery.Where(r => filterProducts.Contains(r.ProductId));

        var affectedProducts = await candidateQuery
            .Select(r => r.ProductId)
            .Distinct()
            .OrderBy(id => id)
            .ToArrayAsync(ct);
        if (affectedProducts.Length == 0) return [];

        await LockAsync(affectedProducts, ct);
        await db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM catalog.stock_reservations
            WHERE product_id = ANY({affectedProducts}) AND NOT released AND NOT consumed AND shortage_quantity > 0
            ORDER BY product_id, created_at, order_id
            FOR UPDATE
            """, ct);

        var stocks = await db.Set<ProductStock>()
            .AsNoTracking()
            .Where(s => affectedProducts.Contains(s.ProductId))
            .Select(s => new
            {
                s.ProductId,
                s.Quantity,
                s.ReservedQuantity,
                s.WarehouseOrgId,
                s.WarehouseStoreId,
            })
            .ToDictionaryAsync(s => s.ProductId, ct);

        var freeByProduct = stocks.ToDictionary(
            kv => kv.Key,
            kv => (int)Math.Clamp(Math.Floor(kv.Value.Quantity - kv.Value.ReservedQuantity), 0m, int.MaxValue));

        var rowsQuery = db.Set<StockReservation>()
            .AsNoTracking()
            .Where(r => !r.Released && !r.Consumed && r.ShortageQuantity > 0 && affectedProducts.Contains(r.ProductId));
        if (filterOrders is not null) rowsQuery = rowsQuery.Where(r => filterOrders.Contains(r.OrderId));

        var rows = await rowsQuery
            .OrderBy(r => r.CreatedAt)
            .ThenBy(r => r.OrderId)
            .ThenBy(r => r.ProductId)
            .ToListAsync(ct);

        var allocations = new List<ShortageAllocationItemDto>();
        var reservedIncrements = new Dictionary<Guid, int>();

        foreach (var row in rows)
        {
            var free = freeByProduct.GetValueOrDefault(row.ProductId, 0);
            if (free <= 0) continue;

            var allocate = Math.Min(row.ShortageQuantity, free);
            var newWarehouse = row.Quantity + allocate;
            var remainingShortage = row.ShortageQuantity - allocate;
            freeByProduct[row.ProductId] = free - allocate;
            reservedIncrements[row.ProductId] = reservedIncrements.GetValueOrDefault(row.ProductId, 0) + allocate;

            var stock = stocks[row.ProductId];
            var orgId = row.Quantity == 0 ? stock.WarehouseOrgId : row.WarehouseOrgId;
            var storeId = row.Quantity == 0 ? stock.WarehouseStoreId : row.WarehouseStoreId;

            await db.Set<StockReservation>()
                .Where(r => r.OrderId == row.OrderId && r.ProductId == row.ProductId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Quantity, newWarehouse)
                    .SetProperty(r => r.ShortageQuantity, remainingShortage)
                    .SetProperty(r => r.WarehouseOrgId, orgId)
                    .SetProperty(r => r.WarehouseStoreId, storeId), ct);

            allocations.Add(new ShortageAllocationItemDto(row.OrderId, row.ProductId, allocate, remainingShortage));
        }

        foreach (var (productId, delta) in reservedIncrements.OrderBy(kv => kv.Key))
        {
            var updated = await db.Set<ProductStock>()
                .Where(s => s.ProductId == productId && s.Quantity - s.ReservedQuantity >= delta)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.ReservedQuantity, p => p.ReservedQuantity + delta), ct);
            if (updated != 1) throw new InvalidOperationException("Shortage allocation exceeded locked stock.");
        }

        if (allocations.Count > 0)
        {
            outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = true });
        }

        return allocations;
    }

    public async Task<IReadOnlyList<OrderProductReservationDto>> GetOrderReservationsAsync(Guid orderId, CancellationToken ct) =>
        await db.Set<StockReservation>()
            .AsNoTracking()
            .Where(r => r.OrderId == orderId)
            .OrderBy(r => r.ProductId)
            .Select(r => new OrderProductReservationDto(
                r.OrderId,
                r.ProductId,
                r.Quantity,
                r.ShortageQuantity,
                r.Consumed,
                r.Released,
                r.WarehouseOrgId,
                r.WarehouseStoreId))
            .ToListAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<OrderProductReservationDto>>> GetOrdersReservationsAsync(
        IReadOnlyCollection<Guid> orderIds,
        CancellationToken ct)
    {
        var ids = orderIds.Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<Guid, IReadOnlyList<OrderProductReservationDto>>();

        var rows = await db.Set<StockReservation>()
            .AsNoTracking()
            .Where(r => ids.Contains(r.OrderId))
            .OrderBy(r => r.OrderId)
            .ThenBy(r => r.ProductId)
            .Select(r => new OrderProductReservationDto(
                r.OrderId,
                r.ProductId,
                r.Quantity,
                r.ShortageQuantity,
                r.Consumed,
                r.Released,
                r.WarehouseOrgId,
                r.WarehouseStoreId))
            .ToListAsync(ct);

        return rows
            .GroupBy(r => r.OrderId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<OrderProductReservationDto>)g.ToList());
    }

    public Task<bool> HasUnfulfilledShortageAsync(Guid orderId, CancellationToken ct) =>
        db.Set<StockReservation>()
            .AsNoTracking()
            .AnyAsync(r => r.OrderId == orderId && !r.Released && !r.Consumed && r.ShortageQuantity > 0, ct);

    public async Task<IReadOnlySet<Guid>> FilterOrdersWithShortageAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken ct)
    {
        var ids = orderIds.Distinct().ToArray();
        if (ids.Length == 0) return new HashSet<Guid>();

        var matched = await db.Set<StockReservation>()
            .AsNoTracking()
            .Where(r => ids.Contains(r.OrderId) && !r.Released && !r.Consumed && r.ShortageQuantity > 0)
            .Select(r => r.OrderId)
            .Distinct()
            .ToListAsync(ct);
        return matched.ToHashSet();
    }

    private Task<bool> IsPosFulfilledOrderAsync(Guid orderId, CancellationToken ct) =>
        db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value"
            FROM accounting.sales_ledger
            WHERE linked_order_id = {orderId}
            LIMIT 1
            """).AnyAsync(ct);

    private async Task RestoreStockAsync(StockReservation row, int delta, CancellationToken ct)
    {
        if (row.WarehouseOrgId.HasValue && row.WarehouseStoreId.HasValue)
        {
            var returnId = Guid.CreateVersion7(time.GetUtcNow());
            var restored = await db.Database.ExecuteSqlAsync($"""
                WITH movement AS (
                    UPDATE accounting.warehouse_stock
                    SET quantity = quantity + {delta}
                    WHERE org_id = {row.WarehouseOrgId} AND store_id = {row.WarehouseStoreId} AND product_id = {row.ProductId}
                    RETURNING org_id, store_id, product_id, quantity
                ) INSERT INTO accounting.order_returns(id, order_id, product_id, org_id, store_id, quantity, balance)
                SELECT {returnId}, {row.OrderId}, product_id, org_id, store_id, {delta}, quantity FROM movement
                """, ct);
            if (restored == 1)
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE catalog.product_stock s SET quantity = w.quantity, updated_at = now()
                    FROM accounting.warehouse_stock w
                    WHERE (s.product_id, s.warehouse_org_id, s.warehouse_store_id) = (w.product_id, w.org_id, w.store_id)
                        AND w.product_id = {row.ProductId} AND w.org_id = {row.WarehouseOrgId} AND w.store_id = {row.WarehouseStoreId}
                    """, ct);
            }
            return;
        }

        await db.Set<ProductStock>().Where(s => s.ProductId == row.ProductId && s.WarehouseOrgId == null && s.WarehouseStoreId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Quantity, p => p.Quantity + delta)
                .SetProperty(p => p.UpdatedAt, time.GetUtcNow()), ct);
    }

    private async Task FulfillAsync(IReadOnlyCollection<Guid> orderIds, bool reconciled, CancellationToken ct)
    {
        var pending = db.Set<StockReservation>().Where(r => orderIds.Contains(r.OrderId) &&
            (reconciled ? (!r.Released || !r.Consumed) : (!r.Released && !r.Consumed)));
        await LockAsync(await pending.Select(r => r.ProductId).Distinct().ToArrayAsync(ct), ct);
        var rows = await pending.AsNoTracking().OrderBy(r => r.ProductId).ThenBy(r => r.OrderId).ToListAsync(ct);

        if (!reconciled && rows.Any(r => !r.Consumed && !r.Released && r.ShortageQuantity > 0))
        {
            throw new StockShortageException("Замовлення має непокритий дефіцит на дозакупівлю. Спершу оприбуткуйте товар на склад.");
        }

        var availabilityChanged = false;
        foreach (var row in rows)
        {
            var managed = row.WarehouseStoreId.HasValue;
            if (managed && !row.Consumed && row.Quantity > 0)
            {
                var shipped = await db.Database.ExecuteSqlAsync($"""
                    WITH movement AS (
                        UPDATE accounting.warehouse_stock w SET quantity=w.quantity-{row.Quantity}
                        FROM catalog.product_stock s WHERE w.org_id={row.WarehouseOrgId} AND w.store_id={row.WarehouseStoreId}
                        AND w.product_id={row.ProductId} AND s.product_id=w.product_id AND w.quantity-{row.Quantity} >=
                            CASE WHEN (s.warehouse_org_id,s.warehouse_store_id)=(w.org_id,w.store_id)
                                THEN s.reserved_quantity-{(row.Released ? 0 : row.Quantity)} ELSE 0 END
                        RETURNING w.org_id,w.store_id,w.product_id,w.quantity
                    ) INSERT INTO accounting.order_shipments(order_id,product_id,org_id,store_id,quantity,balance)
                    SELECT {row.OrderId},product_id,org_id,store_id,{row.Quantity},quantity FROM movement
                    """, ct);
                if (shipped != 1) throw new StockShortageException("Для відвантаження замовлення бракує вільного залишку на його складі.");
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE catalog.product_stock s SET quantity=w.quantity,updated_at=now() FROM accounting.warehouse_stock w
                    WHERE (s.product_id,s.warehouse_org_id,s.warehouse_store_id)=(w.product_id,w.org_id,w.store_id)
                        AND w.product_id={row.ProductId} AND w.org_id={row.WarehouseOrgId} AND w.store_id={row.WarehouseStoreId}
                    """, ct);
            }
            // The shop keeps its own stock: goods that leave it are written off here and their reserve ends with them.
            // A shipment the ERP reports (reconciled) only frees the reserve: its stock sync brings the new quantity.
            var writeOff = !managed && !reconciled && !row.Consumed && !row.Released && row.Quantity > 0;
            if (writeOff)
                await db.Set<ProductStock>().Where(s => s.ProductId == row.ProductId)
                    // A count in the shop may have lowered the stock below the reserve: it never goes under zero.
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.Quantity, p => p.Quantity >= row.Quantity ? p.Quantity - row.Quantity : 0m)
                        .SetProperty(p => p.ReservedQuantity, p => p.ReservedQuantity >= row.Quantity ? p.ReservedQuantity - row.Quantity : 0m)
                        .SetProperty(p => p.UpdatedAt, time.GetUtcNow()), ct);
            else if (!row.Released && row.Quantity > 0)
                await db.Set<ProductStock>().Where(s => s.ProductId == row.ProductId)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.ReservedQuantity, p => p.ReservedQuantity >= row.Quantity ? p.ReservedQuantity - row.Quantity : 0m), ct);
            await db.Set<StockReservation>().Where(r => r.OrderId == row.OrderId && r.ProductId == row.ProductId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Consumed, true)
                    .SetProperty(r => r.Released, true)
                    .SetProperty(r => r.ShortageQuantity, 0), ct);
            availabilityChanged = true;
        }
        if (availabilityChanged) outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = true });
    }
}
