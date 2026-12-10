using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Console.Features.Accounting;
using PoliValko.Fiscal.Contracts;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;

namespace PoliValko.Console.Features.Pos;

public static partial class PosEndpoints
{
    private static async Task<IResult> CreateReturnAsync(
        Guid id,
        CreatePosReturnRequest req,
        HttpContext http,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        ICatalogReservations reservations,
        IOutbox outbox,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (id == Guid.Empty)
            return ValidationError("saleId", "Некоректний ідентифікатор продажу.");
        if (req.Id == Guid.Empty)
            return ValidationError("id", "Некоректний ідентифікатор повернення.");
        if (req.Lines is not { Count: > 0 and <= 250 } || req.Lines.Any(l =>
            l is null || l.ProductId == Guid.Empty || l.Quantity is <= 0 or > 1_000_000
            || decimal.Round(l.Quantity, 3) != l.Quantity))
            return ValidationError("lines", "Вкажіть від 1 до 250 позицій повернення з коректною кількістю.");
        if (req.Lines.Select(l => l.ProductId).Distinct().Count() != req.Lines.Count)
            return ValidationError("lines", "Кожен товар може бути вказаний у поверненні лише один раз.");
        if (req.CashAmount < 0 || decimal.Round(req.CashAmount, 2) != req.CashAmount)
            return ValidationError("cashAmount", "Сума готівки має бути невід’ємною, до копійки.");
        if (req.CardAmount < 0 || decimal.Round(req.CardAmount, 2) != req.CardAmount)
            return ValidationError("cardAmount", "Сума карткою має бути невід’ємною, до копійки.");
        if (req.DebtOffsetAmount < 0 || decimal.Round(req.DebtOffsetAmount, 2) != req.DebtOffsetAmount)
            return ValidationError("debtOffsetAmount", "Сума списання боргу має бути невід’ємною, до копійки.");
        if (req.Reason is { Length: > 500 })
            return ValidationError("reason", "Причина повернення має бути до 500 символів.");

        var trimmedReason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        var orgTaxIds = await LoadOrgTaxIdsAsync(db, ct);
        var now = time.GetUtcNow();
        var today = KyivToday(time);
        var returnNumber = $"RET-{today:yyyyMMdd}-{req.Id.ToString("N")[..6].ToUpperInvariant()}";

        PosReturnResultDto committedResult;
        PosRegisterInfo? chosenRegister;
        List<PosReceiptGood> receiptGoods;

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // Lock original POS sale document FIRST to serialize all concurrent partial returns against the same sale.
            var sale = await LoadExistingPosSaleAsync(db, id, forUpdate: true, ct);
            if (sale is null) return Results.NotFound();

            var storeTitle = await db.Database.SqlQuery<string>(
                $"SELECT title AS \"Value\" FROM accounting.references WHERE id = {sale.StoreId}").SingleAsync(ct);
            var orgTaxId = orgTaxIds.GetValueOrDefault(sale.OrgId);

            // Check idempotent retry for req.Id before checking remaining qty.
            var existingReturn = await LoadExistingPosReturnAsync(db, req.Id, forUpdate: true, ct);
            if (existingReturn is not null)
            {
                var existingResult = ToReturnResult(existingReturn, sale.Number, storeTitle, orgTaxId);
                var existingPairs = existingResult.Lines
                    .OrderBy(l => l.ProductId)
                    .Select(l => (l.ProductId, l.Quantity))
                    .ToList();
                var requestedPairs = req.Lines
                    .OrderBy(l => l.ProductId)
                    .Select(l => (l.ProductId, l.Quantity))
                    .ToList();

                if (existingResult.SaleDocumentId != id
                    || existingResult.CashAmount != req.CashAmount
                    || existingResult.CardAmount != req.CardAmount
                    || existingResult.DebtOffsetAmount != req.DebtOffsetAmount
                    || existingResult.IssueFiscalReceipt != req.IssueFiscalReceipt
                    || !existingPairs.SequenceEqual(requestedPairs))
                {
                    return Conflict("Повернення з таким ідентифікатором уже проведено з іншими реквізитами.");
                }

                await tx.CommitAsync(ct);
                return Results.Ok(existingResult);
            }

            if (sale.Status != "posted")
                return Conflict("Повернення можливе лише для проведеного касового продажу.");

            var saleOrderId = ExtractPosGuid(sale.Details, "orderId");
            LinkedOrderForReturnRow? linkedOrder = null;
            List<LinkedOrderItemRow> linkedOrderItems = [];
            List<ExistingOrderRefundRow> existingOrderRefunds = [];
            List<ExistingOrderRefundLineRow> existingOrderRefundLines = [];
            if (saleOrderId is { } linkedOrderId)
            {
                linkedOrder = (await db.Database.SqlQuery<LinkedOrderForReturnRow>($"""
                    SELECT id, number, status, payment_method, payment_status, total, refunded_amount
                    FROM ordering.orders
                    WHERE id = {linkedOrderId}
                    FOR UPDATE
                    """).ToListAsync(ct)).SingleOrDefault();

                if (linkedOrder is not null)
                {
                    linkedOrderItems = await db.Database.SqlQuery<LinkedOrderItemRow>($"""
                        SELECT id, product_id, quantity, unit_price, line_total
                        FROM ordering.order_items
                        WHERE order_id = {linkedOrder.Id}
                        ORDER BY id
                        """).ToListAsync(ct);

                    existingOrderRefunds = await db.Database.SqlQuery<ExistingOrderRefundRow>($"""
                        SELECT id, amount
                        FROM ordering.order_refunds
                        WHERE order_id = {linkedOrder.Id} AND status <> 'Failed'
                        """).ToListAsync(ct);

                    existingOrderRefundLines = await db.Database.SqlQuery<ExistingOrderRefundLineRow>($"""
                        SELECT l.refund_id, l.order_item_id, i.product_id, l.quantity, l.amount
                        FROM ordering.order_refund_lines l
                        JOIN ordering.order_refunds r ON r.id = l.refund_id
                        JOIN ordering.order_items i ON i.id = l.order_item_id
                        WHERE r.order_id = {linkedOrder.Id} AND r.status <> 'Failed'
                        """).ToListAsync(ct);
                }
            }

            var saleLines = ParseProductLines(sale.Details)
                .GroupBy(l => l.ProductId)
                .ToDictionary(
                    g => g.Key,
                    g =>
                    {
                        var first = g.First();
                        var totalQty = g.Sum(x => x.Quantity);
                        var totalSum = g.Sum(x => x.Total);
                        var avgPrice = g.Select(x => x.Price).Distinct().Count() == 1
                            ? first.Price
                            : decimal.Round(totalSum / totalQty, 2, MidpointRounding.AwayFromZero);
                        return new ParsedProductLine(first.ProductId, first.Name, first.Sku, totalQty, avgPrice, first.ListPrice, totalSum);
                    });

            var priorReturnRows = await db.Database.SqlQuery<PriorPosReturnRow>($"""
                SELECT id, coalesce(total, 0) AS total, details::text AS details
                FROM accounting.documents
                WHERE source_account = 'polivalko-native'
                  AND lower(parent_ref) = lower({id.ToString()})
                  AND parent_kind = 'invoice'
                  AND entity_type = 'customerReturn'
                  AND kind = 'customerReturn'
                  AND status = 'posted'
                """).ToListAsync(ct);

            var returnedSoFar = new Dictionary<Guid, decimal>();
            var posSyncedOrderRefundIds = new HashSet<Guid>();
            var priorPosReturnedTotal = 0m;
            foreach (var pr in priorReturnRows)
            {
                priorPosReturnedTotal += pr.Total;
                posSyncedOrderRefundIds.Add(pr.Id);
                if (ExtractPosGuid(pr.Details, "orderRefundId") is { } syncedRefundId)
                {
                    posSyncedOrderRefundIds.Add(syncedRefundId);
                }

                foreach (var pl in ParseProductLines(pr.Details))
                {
                    returnedSoFar[pl.ProductId] = returnedSoFar.GetValueOrDefault(pl.ProductId) + pl.Quantity;
                }
            }

            var externalRefundedAmount = existingOrderRefunds
                .Where(r => !posSyncedOrderRefundIds.Contains(r.Id))
                .Sum(r => r.Amount);
            var externalReturnedByProduct = existingOrderRefundLines
                .Where(l => !posSyncedOrderRefundIds.Contains(l.RefundId))
                .GroupBy(l => l.ProductId)
                .ToDictionary(g => g.Key, g => (decimal)g.Sum(x => x.Quantity));
            var allOrderRefundedByItemId = existingOrderRefundLines
                .GroupBy(l => l.OrderItemId)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
            var linkedOrderItemsByProduct = linkedOrderItems
                .GroupBy(i => i.ProductId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var returnLines = new List<PosReturnLineDto>(req.Lines.Count);
            foreach (var reqLine in req.Lines)
            {
                if (!saleLines.TryGetValue(reqLine.ProductId, out var sold))
                    return ValidationError("lines", "Один із товарів не входить до складу вихідного продажу.");

                if (linkedOrder is not null
                    && linkedOrderItemsByProduct.ContainsKey(reqLine.ProductId)
                    && decimal.Truncate(reqLine.Quantity) != reqLine.Quantity)
                {
                    return ValidationError("lines", $"Кількість повернення для товару замовлення «{sold.Name}» має бути цілим числом.");
                }

                var alreadyReturned = returnedSoFar.GetValueOrDefault(reqLine.ProductId)
                    + externalReturnedByProduct.GetValueOrDefault(reqLine.ProductId);
                var remaining = sold.Quantity - alreadyReturned;
                if (reqLine.Quantity > remaining)
                {
                    return Conflict(
                        $"Кількість повернення для «{sold.Name}» ({reqLine.Quantity.ToString("0.###", CultureInfo.InvariantCulture)}) перевищує залишок до повернення ({Math.Max(0m, remaining).ToString("0.###", CultureInfo.InvariantCulture)}).");
                }

                var lineTotal = decimal.Round(reqLine.Quantity * sold.Price, 2, MidpointRounding.AwayFromZero);
                returnLines.Add(new PosReturnLineDto(sold.ProductId, sold.Name, sold.Sku, reqLine.Quantity, sold.Price, lineTotal));
            }

            var returnTotal = returnLines.Sum(l => l.Total);
            if (returnTotal <= 0m)
                return ValidationError("lines", "Сума повернення має бути більшою за 0.");
            var returnSettled = req.CashAmount + req.CardAmount + req.DebtOffsetAmount;
            if (returnSettled != returnTotal)
                return ValidationError("payment", $"Сума повернення ({returnSettled:F2} грн) має дорівнювати сумі позицій ({returnTotal:F2} грн).");
            if (priorPosReturnedTotal + externalRefundedAmount + returnTotal > sale.Total)
            {
                var remainingPaid = Math.Max(0m, sale.Total - priorPosReturnedTotal - externalRefundedAmount);
                return Conflict($"Сума повернення ({returnTotal:F2} грн) перевищує залишок за чеком ({remainingPaid:F2} грн).");
            }

            var currentSaleDue = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(due, 0) AS "Value"
                FROM accounting.invoice_operations
                WHERE id = {id}
                """).SingleOrDefaultAsync(ct);

            if (req.DebtOffsetAmount > currentSaleDue)
            {
                return Conflict($"Сума списання боргу ({req.DebtOffsetAmount:F2} грн) перевищує поточний залишок боргу за чеком ({currentSaleDue:F2} грн).");
            }

            var moneyRefund = req.CashAmount + req.CardAmount;
            if (moneyRefund > 0m)
            {
                var actualPaidOnSale = await db.Database.SqlQuery<decimal>($"""
                    SELECT (
                        coalesce((SELECT sum(amount) FROM accounting.invoice_payments WHERE document_id = {id}), 0)
                        + coalesce((SELECT sum(amount) FROM accounting.gift_certificate_redemptions WHERE sale_document_id = {id}), 0)
                    ) AS "Value"
                    """).SingleAsync(ct);

                var priorMoneyRefunded = priorReturnRows.Sum(pr =>
                {
                    var pm = ParsePosMetadata(pr.Details);
                    return pm.CashAmount + pm.CardAmount;
                });

                var maxMoneyRefundable = Math.Max(0m, actualPaidOnSale - priorMoneyRefunded - externalRefundedAmount);
                if (moneyRefund > maxMoneyRefundable)
                {
                    return Conflict(
                        $"Неможливо повернути {moneyRefund:F2} грн коштами: за цим чеком фактично сплачено (за вирахуванням попередніх повернень) лише {maxMoneyRefundable:F2} грн. Неоплачену частину ({currentSaleDue:F2} грн) спишіть із боргу.");
                }
            }

            var saleRegisterId = ExtractPosGuid(sale.Details, "registerId");
            chosenRegister = saleRegisterId is { } srid
                ? registers.SingleOrDefault(r => r.Id == srid && r.OrgId == sale.OrgId)
                : ResolvePosFallbackRegister(registers, sale.OrgId);

            if (req.IssueFiscalReceipt)
            {
                if (chosenRegister is null)
                    return ValidationError("registerId", "Не знайдено ПРРО цього ФОПа для видачі фіскального чека повернення.");
                if (!chosenRegister.Enabled)
                    return ValidationError("registerId", $"ПРРО «{chosenRegister.Label}» вимкнено. Увімкніть його або зніміть прапорець фіскального чека.");
            }

            // Prefer the exact cashbox/bank accounts used in the original POS sale on the SAME FOP.
            var origCashAccId = ExtractPosGuid(sale.Details, "cashAccountId");
            var origBankAccId = ExtractPosGuid(sale.Details, "bankAccountId");
            if (origCashAccId is null || origBankAccId is null)
            {
                var origPayments = await db.Database.SqlQuery<SalePaymentAccountRow>($"""
                    SELECT method, account_id
                    FROM accounting.invoice_payments
                    WHERE document_id = {id} AND account_id IS NOT NULL
                    """).ToListAsync(ct);
                origCashAccId ??= origPayments.FirstOrDefault(p => p.Method == "cash")?.AccountId;
                origBankAccId ??= origPayments.FirstOrDefault(p => p.Method == "bank")?.AccountId;
            }

            AccountLockInfo? cashAccount = null;
            if (req.CashAmount > 0)
            {
                cashAccount = origCashAccId.HasValue
                    ? await ResolveMoneyAccountAsync(db, sale.OrgId, "cash", origCashAccId, today, ct)
                      ?? await ResolveMoneyAccountAsync(db, sale.OrgId, "cash", null, today, ct)
                    : await ResolveMoneyAccountAsync(db, sale.OrgId, "cash", null, today, ct);
                if (cashAccount is null)
                    return Conflict($"У організації «{sale.Organization}» не знайдено активної готівкової каси на дату {today:yyyy-MM-dd}.");
            }

            AccountLockInfo? bankAccount = null;
            if (req.CardAmount > 0)
            {
                bankAccount = origBankAccId.HasValue
                    ? await ResolveMoneyAccountAsync(db, sale.OrgId, "bank", origBankAccId, today, ct)
                      ?? await ResolveMoneyAccountAsync(db, sale.OrgId, "bank", null, today, ct)
                    : await ResolveMoneyAccountAsync(db, sale.OrgId, "bank", null, today, ct);
                if (bankAccount is null)
                    return Conflict($"У організації «{sale.Organization}» не знайдено активного банківського рахунку на дату {today:yyyy-MM-dd}.");
            }

            // Determine exact stock restoration targets from original sale's details->'pos'.
            var (saleStockOrgs, saleUnlinked) = ParsePosStockMetadata(sale.Details);
            var warehouseRestores = new Dictionary<Guid, List<(Guid ProductId, decimal Qty)>>();
            var unlinkedRestores = new List<(Guid ProductId, decimal Qty)>();

            var allReturnProductIds = returnLines.Select(l => l.ProductId).Distinct().OrderBy(x => x).ToArray();
            await reservations.LockAsync(allReturnProductIds, ct);

            var currentCatStocks = await db.Database.SqlQuery<CatalogStockRow>($"""
                SELECT product_id, quantity, reserved_quantity, warehouse_org_id, warehouse_store_id
                FROM catalog.product_stock
                WHERE product_id = ANY({allReturnProductIds})
                """).ToDictionaryAsync(s => s.ProductId, ct);

            var returnStockOrgsMap = new Dictionary<string, Guid>();

            foreach (var line in returnLines)
            {
                if (saleUnlinked.ContainsKey(line.ProductId) && !saleStockOrgs.ContainsKey(line.ProductId))
                {
                    if (currentCatStocks.TryGetValue(line.ProductId, out var cs) && cs.WarehouseOrgId is { } linkedOrg && cs.WarehouseStoreId is { } linkedStore && linkedStore == sale.StoreId)
                    {
                        if (!warehouseRestores.TryGetValue(linkedOrg, out var list))
                        {
                            list = [];
                            warehouseRestores[linkedOrg] = list;
                        }
                        list.Add((line.ProductId, line.Quantity));
                        returnStockOrgsMap[line.ProductId.ToString()] = linkedOrg;
                    }
                    else
                    {
                        unlinkedRestores.Add((line.ProductId, line.Quantity));
                    }
                }
                else
                {
                    var targetOrg = saleStockOrgs.GetValueOrDefault(line.ProductId, sale.OrgId);
                    if (!warehouseRestores.TryGetValue(targetOrg, out var list))
                    {
                        list = [];
                        warehouseRestores[targetOrg] = list;
                    }
                    list.Add((line.ProductId, line.Quantity));
                    returnStockOrgsMap[line.ProductId.ToString()] = targetOrg;
                }
            }

            var positions = returnLines.Select(l => new
            {
                product = new { id = l.ProductId, title = l.Name, sku = l.Sku },
                store = new { external_id = sale.StoreId.ToString(), title = storeTitle },
                quantity = l.Quantity,
                price = l.Price,
                total = l.Total,
            }).ToList();

            var draftRequest = new NewDraft(
                req.Id,
                sale.PartnerId,
                "customerReturn",
                returnNumber,
                today,
                sale.OrgId.ToString(),
                sale.StoreId.ToString(),
                returnLines.Select(l => new NewLine(l.ProductId, l.Quantity, l.Price)).ToList());

            var syncedOrderRefundLines = new List<(Guid OrderItemId, Guid ProductId, int Quantity, decimal Amount)>();
            if (linkedOrder is not null)
            {
                foreach (var retLine in returnLines)
                {
                    if (!linkedOrderItemsByProduct.TryGetValue(retLine.ProductId, out var orderItemsForProduct))
                        continue;

                    var remainingToSync = (int)decimal.Truncate(retLine.Quantity);
                    foreach (var oi in orderItemsForProduct)
                    {
                        if (remainingToSync <= 0) break;
                        var itemRemaining = oi.Quantity - allOrderRefundedByItemId.GetValueOrDefault(oi.Id);
                        if (itemRemaining <= 0) continue;

                        var take = Math.Min(remainingToSync, itemRemaining);
                        var lineRefundAmount = take == retLine.Quantity
                            ? retLine.Total
                            : decimal.Round(retLine.Total * take / retLine.Quantity, 2, MidpointRounding.AwayFromZero);
                        syncedOrderRefundLines.Add((oi.Id, oi.ProductId, take, lineRefundAmount));
                        remainingToSync -= take;
                    }
                }
            }

            Guid? syncedOrderRefundId = syncedOrderRefundLines.Count > 0 ? req.Id : null;
            var returnShiftId = await PosOperationsEndpoints.FindOpenShiftIdAsync(db, sale.OrgId, sale.StoreId, chosenRegister?.Id, ct);

            var detailsJson = JsonSerializer.Serialize(new
            {
                origin = "pos",
                request = draftRequest,
                products = positions,
                pos = new
                {
                    saleDocumentId = id,
                    saleNumber = sale.Number,
                    shiftId = returnShiftId,
                    orderId = linkedOrder?.Id ?? saleOrderId,
                    orderNumber = linkedOrder?.Number ?? ExtractPosString(sale.Details, "orderNumber"),
                    orderRefundId = syncedOrderRefundId,
                    registerId = chosenRegister?.Id,
                    registerLabel = chosenRegister?.Label,
                    fiscalNumber = chosenRegister?.FiscalNumber,
                    cashAmount = req.CashAmount,
                    cardAmount = req.CardAmount,
                    debtOffsetAmount = req.DebtOffsetAmount,
                    cashAccountId = cashAccount?.Id,
                    bankAccountId = bankAccount?.Id,
                    issueFiscalReceipt = req.IssueFiscalReceipt,
                    reason = trimmedReason,
                    createdAt = now,
                    stockOrgs = returnStockOrgsMap.Count > 0 ? returnStockOrgsMap : null,
                },
            });

            var insertedDoc = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    organization_id, organization, store_ids, partner_ref, partner_title,
                    parent_ref, parent_kind, currency, total, details,
                    native_partner_id, native_org_id, native_store_id)
                VALUES(
                    {req.Id}, 'polivalko-native', {req.Id.ToString()}, 'customerReturn', 'customerReturn', {returnNumber}, {today}, 'posted',
                    {sale.OrgId.ToString()}, {sale.Organization}, ARRAY[{sale.StoreId.ToString()}], {sale.PartnerRef}, {sale.PartnerTitle},
                    {id.ToString()}, 'invoice', 'UAH', {returnTotal}, {detailsJson}::jsonb,
                    {sale.PartnerId}, {sale.OrgId}, {sale.StoreId})
                ON CONFLICT (id) DO NOTHING
                """, ct);

            if (insertedDoc == 0)
                return Conflict("Повернення з таким ідентифікатором уже існує.");

            // Restore warehouse stock atomically in deterministic order.
            var totalSynced = 0;
            foreach (var stockOrg in warehouseRestores.Keys.OrderBy(k => k))
            {
                var items = warehouseRestores[stockOrg].OrderBy(x => x.ProductId).ToList();
                var ids = items.Select(x => x.ProductId).ToArray();
                var lockConflict = await StockPosting.LockAsync(db, reservations, stockOrg, sale.StoreId, ids, today,
                    "Дата повернення передує початковому залишку на цьому складі.", ct);
                if (lockConflict is not null) return Conflict(lockConflict);

                var deltas = items.Select(x => x.Qty).ToArray();
                var (applied, synced) = await StockPosting.ApplyAsync(db, req.Id, stockOrg, sale.StoreId, ids, deltas, ct);
                if (!applied) return Conflict(StockPosting.ShopConflict);
                totalSynced += synced;
            }

            if (unlinkedRestores.Count > 0)
            {
                var orderedUnlinked = unlinkedRestores
                    .GroupBy(x => x.ProductId)
                    .OrderBy(g => g.Key)
                    .Select(g => (ProductId: g.Key, Qty: g.Sum(x => x.Qty)))
                    .ToList();
                var unlinkedIds = orderedUnlinked.Select(x => x.ProductId).ToArray();
                var unlinkedQtys = orderedUnlinked.Select(x => x.Qty).ToArray();
                var updated = await db.Database.ExecuteSqlAsync($"""
                    UPDATE catalog.product_stock ps
                    SET quantity = ps.quantity + u.qty, updated_at = now()
                    FROM unnest({unlinkedIds}, {unlinkedQtys}) AS u(product_id, qty)
                    WHERE ps.product_id = u.product_id
                      AND ps.warehouse_store_id IS NULL
                      AND ps.quantity + u.qty <= 999999999.999
                    """, ct);
                if (updated != orderedUnlinked.Count)
                    return Conflict("Не вдалося відновити залишок товару в каталозі (перевищено ліміт або змінено прив’язку складу).");
                totalSynced += updated;
            }

            if (totalSynced > 0)
            {
                outbox.Enqueue(new StockAvailabilityChanged());
            }

            var staffName = http.User.StaffName();

            if (linkedOrder is not null && syncedOrderRefundId is { } refundId)
            {
                var orderRefundAmount = syncedOrderRefundLines.Sum(l => l.Amount);
                var orderRefundReason = trimmedReason ?? $"Повернення через касу (POS · {returnNumber})";
                if (orderRefundReason.Length > 500) orderRefundReason = orderRefundReason[..500];

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO ordering.order_refunds(
                        id, order_id, method, status, amount, reason, requested_by,
                        provider_ref, error, return_to_stock, created_at, completed_at)
                    VALUES (
                        {refundId}, {linkedOrder.Id}, 'Manual', 'Succeeded', {orderRefundAmount}, {orderRefundReason}, {staffName},
                        NULL, NULL, false, {now}, {now})
                    """, ct);

                var newlyReturnedByItemId = new Dictionary<Guid, int>(syncedOrderRefundLines.Count);
                if (syncedOrderRefundLines.Count > 0)
                {
                    var refundLineIds = new Guid[syncedOrderRefundLines.Count];
                    var orderItemIds = new Guid[syncedOrderRefundLines.Count];
                    var quantities = new int[syncedOrderRefundLines.Count];
                    var amounts = new decimal[syncedOrderRefundLines.Count];
                    for (var i = 0; i < syncedOrderRefundLines.Count; i++)
                    {
                        var line = syncedOrderRefundLines[i];
                        refundLineIds[i] = Guid.CreateVersion7(now);
                        orderItemIds[i] = line.OrderItemId;
                        quantities[i] = line.Quantity;
                        amounts[i] = line.Amount;
                        newlyReturnedByItemId[line.OrderItemId] = newlyReturnedByItemId.GetValueOrDefault(line.OrderItemId) + line.Quantity;
                    }

                    await db.Database.ExecuteSqlAsync($"""
                        INSERT INTO ordering.order_refund_lines(id, refund_id, order_item_id, quantity, amount)
                        SELECT u.id, {refundId}, u.order_item_id, u.quantity, u.amount
                        FROM unnest({refundLineIds}, {orderItemIds}, {quantities}, {amounts}) AS u(id, order_item_id, quantity, amount)
                        """, ct);

                    var resGroups = syncedOrderRefundLines
                        .GroupBy(l => l.ProductId)
                        .OrderBy(g => g.Key)
                        .Select(g => (ProductId: g.Key, Qty: g.Sum(x => x.Quantity)))
                        .ToList();
                    var resProductIds = resGroups.Select(x => x.ProductId).ToArray();
                    var resDecQtys = resGroups.Select(x => x.Qty).ToArray();
                    await db.Database.ExecuteSqlAsync($"""
                        UPDATE catalog.stock_reservations sr
                        SET quantity = GREATEST(0, sr.quantity - u.dec_qty), released = true
                        FROM unnest({resProductIds}, {resDecQtys}) AS u(product_id, dec_qty)
                        WHERE sr.order_id = {linkedOrder.Id} AND sr.product_id = u.product_id
                        """, ct);
                }

                var nextRefundedAmount = linkedOrder.RefundedAmount + orderRefundAmount;
                var allOrderItemsReturned = linkedOrderItems.Count > 0 && linkedOrderItems.All(oi =>
                    allOrderRefundedByItemId.GetValueOrDefault(oi.Id) + newlyReturnedByItemId.GetValueOrDefault(oi.Id) >= oi.Quantity);
                var isFullyRefunded = nextRefundedAmount >= linkedOrder.Total
                    || allOrderItemsReturned
                    || priorPosReturnedTotal + externalRefundedAmount + returnTotal >= sale.Total;
                var nextPaymentStatus = isFullyRefunded ? "Refunded" : "PartiallyRefunded";

                await db.Database.ExecuteSqlAsync($"""
                    UPDATE ordering.orders
                    SET refunded_amount = {nextRefundedAmount},
                        payment_status = {nextPaymentStatus}
                    WHERE id = {linkedOrder.Id}
                    """, ct);

                audit.Record("order.refund_created", "Order", linkedOrder.Number, new
                {
                    id = refundId,
                    method = "Manual",
                    amount = orderRefundAmount,
                    reason = orderRefundReason,
                    lines = syncedOrderRefundLines.Count,
                    returnToStock = false,
                    posReturnDocumentId = req.Id,
                    posReturnNumber = returnNumber,
                });
            }

            // Record outgoing refund payments in invoice_payments + money_transactions on the SAME FOP accounts.
            var pendingRefundLink = syncedOrderRefundId;
            if (req.CashAmount > 0 && cashAccount is not null)
            {
                await RecordPosMoneyMovementAsync(
                    db, req.Id, today, req.CashAmount, isInflow: false, "cash", cashAccount,
                    "Повернення коштів клієнту", $"{returnNumber} (Готівка · {sale.Number})", staffName, ct,
                    linkedOrder?.Id, pendingRefundLink);
                pendingRefundLink = null;
            }

            if (req.CardAmount > 0 && bankAccount is not null)
            {
                await RecordPosMoneyMovementAsync(
                    db, req.Id, today, req.CardAmount, isInflow: false, "bank", bankAccount,
                    "Повернення коштів клієнту", $"{returnNumber} (Картка · {sale.Number})", staffName, ct,
                    linkedOrder?.Id, pendingRefundLink);
                pendingRefundLink = null;
            }

            if (req.DebtOffsetAmount > 0m)
            {
                var offsetId = Guid.CreateVersion7(now);
                await SettlementOperationKeys.ReserveAsync(db, "offset", offsetId, ct);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.settlement_offsets(
                        id, org_id, partner_id, day, amount,
                        receivable_document_id, payable_document_id,
                        is_automatic, note, created_by)
                    VALUES(
                        {offsetId}, {sale.OrgId}, {sale.PartnerId}, {today}, {req.DebtOffsetAmount},
                        {id}, {req.Id}, false,
                        {$"Залік повернення {returnNumber} у рахунок боргу за {sale.Number}"}, {staffName})
                    """, ct);
            }

            audit.Record("pos.return_completed", "AccountingDocument", req.Id.ToString(), new
            {
                saleDocumentId = id,
                saleNumber = sale.Number,
                number = returnNumber,
                total = returnTotal,
                req.CashAmount,
                req.CardAmount,
                req.DebtOffsetAmount,
                orgId = sale.OrgId,
                storeId = sale.StoreId,
                registerId = chosenRegister?.Id,
                req.IssueFiscalReceipt,
                reason = trimmedReason,
            });

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            receiptGoods = returnLines.Select(l => new PosReceiptGood(
                string.IsNullOrWhiteSpace(l.Sku) ? l.ProductId.ToString("N")[..8] : l.Sku,
                l.Name,
                l.Quantity,
                l.Price)).ToList();

            committedResult = new PosReturnResultDto(
                req.Id,
                id,
                sale.Number,
                returnNumber,
                today,
                returnTotal,
                req.CashAmount,
                req.CardAmount,
                sale.OrgId,
                sale.Organization,
                orgTaxId,
                sale.StoreId,
                storeTitle,
                sale.PartnerId,
                sale.PartnerTitle,
                chosenRegister?.Id,
                req.IssueFiscalReceipt,
                trimmedReason,
                now,
                returnLines,
                FiscalReceipt: null,
                FiscalError: null,
                DebtOffsetAmount: req.DebtOffsetAmount);
        }

        if (!req.IssueFiscalReceipt || chosenRegister is null)
        {
            return Results.Ok(committedResult);
        }

        var (fiscalReceipt, fiscalError) = await TryIssueAndPersistFiscalReceiptAsync(
            db, fiscalPos, audit, req.Id, returnNumber, chosenRegister, receiptGoods,
            req.CashAmount, req.CardAmount, 0m, req.DebtOffsetAmount, isReturn: true, ct);

        return Results.Ok(committedResult with
        {
            FiscalReceipt = fiscalReceipt,
            FiscalError = fiscalError,
        });
    }

    private static async Task<IResult> RetryReturnFiscalizeAsync(
        Guid id,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        CancellationToken ct)
    {
        if (!InFlightFiscalizations.TryAdd(id, 0))
            return Conflict("Фіскалізація цього повернення вже виконується. Зачекайте кілька секунд.");

        try
        {
            var registers = await fiscalPos.ListPosRegistersAsync(ct);
            ExistingPosDocRow existing;
            PosReturnResultDto current;
            PosRegisterInfo register;
            IReadOnlyList<PosReceiptGood> goods;

            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                var locked = await LoadExistingPosReturnAsync(db, id, forUpdate: true, ct);
                if (locked is null) return Results.NotFound();
                if (locked.Status != "posted")
                    return Conflict("Фіскалізація можлива лише для проведеного повернення.");

                var storeTitle = await db.Database.SqlQuery<string>(
                    $"SELECT title AS \"Value\" FROM accounting.references WHERE id = {locked.StoreId}").SingleAsync(ct);
                var orgTaxIds = await LoadOrgTaxIdsAsync(db, ct);
                var saleNumber = ExtractPosString(locked.Details, "saleNumber") ?? "";

                current = ToReturnResult(locked, saleNumber, storeTitle, orgTaxIds.GetValueOrDefault(locked.OrgId));
                if (!string.IsNullOrWhiteSpace(current.FiscalReceipt?.FiscalCode))
                {
                    await tx.CommitAsync(ct);
                    return Results.Ok(current);
                }

                PosRegisterInfo? resolvedRegister = current.RegisterId is { } rid && rid != Guid.Empty
                    ? registers.SingleOrDefault(r => r.Id == rid)
                    : ResolvePosFallbackRegister(registers, locked.OrgId);

                if (resolvedRegister is null)
                    return Conflict("ПРРО цього ФОПа для фіскалізації повернення не знайдено.");
                if (resolvedRegister.OrgId != locked.OrgId)
                    return Conflict("Прив’язаний до повернення ПРРО належить іншому ФОПу. Фіскалізацію заблоковано.");
                if (!resolvedRegister.Enabled)
                    return Conflict($"ПРРО «{resolvedRegister.Label}» вимкнено. Увімкніть його в налаштуваннях ПРРО.");

                goods = ExtractGoodsFromDetails(locked.Details);
                if (goods.Count == 0)
                    return Conflict("У документі повернення відсутні товарні позиції для фіскалізації.");

                var resolvedRegIdText = resolvedRegister.Id.ToString();
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.documents
                    SET details = details || jsonb_build_object(
                        'pos', (CASE WHEN jsonb_typeof(details->'pos') = 'object' THEN details->'pos' ELSE jsonb_build_object() END)
                            || jsonb_build_object(
                                'issueFiscalReceipt', true,
                                'registerId', {resolvedRegIdText}::text,
                                'registerLabel', {resolvedRegister.Label}::text,
                                'fiscalNumber', {resolvedRegister.FiscalNumber}::text
                            )
                    )
                    WHERE id = {id}
                    """, ct);

                await tx.CommitAsync(ct);
                existing = locked;
                register = resolvedRegister;
            }

            var (fiscalReceipt, fiscalError) = await TryIssueAndPersistFiscalReceiptAsync(
                db, fiscalPos, audit, id, existing.Number, register, goods,
                current.CashAmount, current.CardAmount, 0m, current.DebtOffsetAmount, isReturn: true, ct);

            return Results.Ok(current with
            {
                RegisterId = register.Id,
                IssueFiscalReceipt = true,
                FiscalReceipt = fiscalReceipt,
                FiscalError = fiscalError,
            });
        }
        finally
        {
            InFlightFiscalizations.TryRemove(id, out _);
        }
    }
}
