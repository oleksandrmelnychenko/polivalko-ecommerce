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
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Pos;

public static partial class PosEndpoints
{
    private static async Task<IResult> CreateSaleAsync(
        CreatePosSaleRequest req,
        HttpContext http,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        ICatalogReservations reservations,
        ICatalogWarehouseSource warehouseSource,
        IOutbox outbox,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (req.Id == Guid.Empty)
            return ValidationError("id", "Некоректний ідентифікатор продажу.");
        if (req.StoreId == Guid.Empty)
            return ValidationError("storeId", "Оберіть склад відвантаження.");
        if (req.Lines is not { Count: > 0 and <= 250 } || req.Lines.Any(l =>
            l is null || l.ProductId == Guid.Empty || l.Quantity is <= 0 or > 1_000_000
            || decimal.Round(l.Quantity, 3) != l.Quantity
            || l.Price is <= 0 or > 100_000_000
            || decimal.Round(l.Price, 2) != l.Price))
            return ValidationError("lines", "Додайте від 1 до 250 товарів із коректною кількістю та ціною (більшою за 0).");
        if (req.DiscountPercent is < 0m or > 50m || decimal.Round(req.DiscountPercent, 2) != req.DiscountPercent)
            return ValidationError("discountPercent", "Знижка має бути в межах від 0% до 50% (до 2 знаків після коми).");
        if (req.CashAmount < 0 || decimal.Round(req.CashAmount, 2) != req.CashAmount)
            return ValidationError("cashAmount", "Сума готівки має бути невід’ємною, до копійки.");
        if (req.CardAmount < 0 || decimal.Round(req.CardAmount, 2) != req.CardAmount)
            return ValidationError("cardAmount", "Сума карткою має бути невід’ємною, до копійки.");
        if (req.DebtAmount < 0 || decimal.Round(req.DebtAmount, 2) != req.DebtAmount)
            return ValidationError("debtAmount", "Сума в борг має бути невід’ємною, до копійки.");
        if (req.GiftCertificateAmount < 0 || decimal.Round(req.GiftCertificateAmount, 2) != req.GiftCertificateAmount)
            return ValidationError("giftCertificateAmount", "Сума сертифіката має бути невід’ємною, до копійки.");
        var certCode = string.IsNullOrWhiteSpace(req.GiftCertificateCode) ? null : req.GiftCertificateCode.Trim().ToUpperInvariant();
        if (req.GiftCertificateAmount > 0m && certCode is null)
            return ValidationError("giftCertificateCode", "Вкажіть код подарункового сертифіката.");
        if (req.GiftCertificateAmount == 0m) certCode = null;
        if (req.DebtAmount > 0m && (req.PartnerId is null || req.PartnerId == Guid.Empty))
            return ValidationError("partnerId", "Продаж у борг можливий лише для контрагента, внесеного в базу. Оберіть клієнта за телефоном або назвою.");
        if (req.Comment is { Length: > 500 })
            return ValidationError("comment", "Коментар має бути до 500 символів.");

        var orderRef = string.IsNullOrWhiteSpace(req.OrderNumber) ? null : req.OrderNumber.Trim();
        if (orderRef is { Length: > 64 })
            return ValidationError("orderNumber", "Некоректний номер замовлення.");

        var computedLines = new List<ComputedSaleLine>(req.Lines.Count);
        foreach (var l in req.Lines)
        {
            var netPrice = req.DiscountPercent > 0m
                ? decimal.Round(l.Price * (100m - req.DiscountPercent) / 100m, 2, MidpointRounding.AwayFromZero)
                : l.Price;
            if (netPrice <= 0m)
                return ValidationError("discountPercent", "Ціна позиції після знижки має бути більшою за 0,01 грн.");

            var grossTotal = decimal.Round(l.Quantity * l.Price, 2, MidpointRounding.AwayFromZero);
            var lineTotal = decimal.Round(l.Quantity * netPrice, 2, MidpointRounding.AwayFromZero);
            computedLines.Add(new ComputedSaleLine(l.ProductId, l.Quantity, l.Price, netPrice, grossTotal, lineTotal));
        }

        var subtotal = computedLines.Sum(l => l.GrossTotal);
        var total = computedLines.Sum(l => l.LineTotal);
        var discountAmount = Math.Max(0m, subtotal - total);
        if (total <= 0m)
            return ValidationError("lines", "Сума продажу має бути більшою за 0.");
        var settledTotal = req.CashAmount + req.CardAmount + req.DebtAmount + req.GiftCertificateAmount;
        if (settledTotal != total)
            return ValidationError("payment", $"Сума оплати ({settledTotal:F2} грн) має дорівнювати сумі чека ({total:F2} грн).");

        var registers = await fiscalPos.ListPosRegistersAsync(ct);
        PosRegisterInfo? register = null;
        if (req.RegisterId is { } registerId && registerId != Guid.Empty)
        {
            register = registers.SingleOrDefault(r => r.Id == registerId);
            if (register is null)
                return ValidationError("registerId", "Обраний ПРРО не знайдено.");
            if (req.IssueFiscalReceipt && !register.Enabled)
                return ValidationError("registerId", $"ПРРО «{register.Label}» вимкнено. Увімкніть його або зніміть прапорець фіскального чека.");
        }
        else if (req.IssueFiscalReceipt)
        {
            return ValidationError("registerId", "Оберіть активний ПРРО для видачі фіскального чека.");
        }

        var defaultWh = await warehouseSource.GetDefaultWarehouseAsync(ct);
        var sellingOrgId = register?.OrgId ?? req.OrgId ?? defaultWh?.OrgId;
        if (register is null && (sellingOrgId is null || sellingOrgId == Guid.Empty))
        {
            sellingOrgId = await ResolveFallbackOrgIdAsync(db, registers, activeAccounts: null, ct);
        }

        if (sellingOrgId is not { } orgId || orgId == Guid.Empty)
        {
            return ValidationError(
                "orgId",
                register is not null
                    ? "Для обраного ПРРО не вказано організацію (ФОП). Прив’яжіть ФОП у налаштуваннях ПРРО."
                    : "Не вдалося визначити організацію (ФОП) для продажу. Прив’яжіть ФОП у налаштуваннях ПРРО або оберіть склад за замовчуванням.");
        }

        var orgTaxIds = await LoadOrgTaxIdsAsync(db, ct);
        var now = time.GetUtcNow();
        var today = KyivToday(time);
        var number = $"POS-{today:yyyyMMdd}-{req.Id.ToString("N")[..6].ToUpperInvariant()}";
        var trimmedComment = string.IsNullOrWhiteSpace(req.Comment) ? null : req.Comment.Trim();

        PosSaleResultDto committedResult;
        List<PosReceiptGood> receiptGoods;

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var existing = await LoadExistingPosSaleAsync(db, req.Id, forUpdate: true, ct);
            if (existing is not null)
            {
                var storeTitleExisting = await db.Database.SqlQuery<string>(
                    $"SELECT title AS \"Value\" FROM accounting.references WHERE id = {existing.StoreId}").SingleAsync(ct);
                var existingResult = ToSaleResult(existing, storeTitleExisting, orgTaxIds.GetValueOrDefault(existing.OrgId));
                var existingLines = ExtractLineTuplesFromDetails(existing.Details);
                var requestedLines = computedLines.Select(l => (l.ProductId, l.Quantity, l.NetPrice)).ToList();
                var existingOrderId = ExtractPosString(existing.Details, "orderId");
                var orderMatches = orderRef is null
                    ? existingResult.OrderNumber is null
                    : string.Equals(existingResult.OrderNumber, orderRef, StringComparison.OrdinalIgnoreCase)
                      || string.Equals(existingOrderId, orderRef, StringComparison.OrdinalIgnoreCase);

                if (existing.Total != total
                    || existing.OrgId != orgId
                    || existing.StoreId != req.StoreId
                    || existingResult.CashAmount != req.CashAmount
                    || existingResult.CardAmount != req.CardAmount
                    || existingResult.DebtAmount != req.DebtAmount
                    || existingResult.GiftCertificateAmount != req.GiftCertificateAmount
                    || !string.Equals(existingResult.GiftCertificateCode, certCode, StringComparison.OrdinalIgnoreCase)
                    || existingResult.RegisterId != register?.Id
                    || existingResult.IssueFiscalReceipt != req.IssueFiscalReceipt
                    || existingResult.DiscountPercent != req.DiscountPercent
                    || !orderMatches
                    || !existingLines.SequenceEqual(requestedLines))
                {
                    return Conflict("Продаж із таким ідентифікатором уже проведено з іншими реквізитами.");
                }

                await tx.CommitAsync(ct);
                return Results.Ok(existingResult);
            }

            var refRows = await db.Database.SqlQuery<PosRefTitleRow>($"""
                SELECT id, kind, title
                FROM accounting.references
                WHERE (id = {orgId} AND kind = 'organization')
                   OR (id = {req.StoreId} AND kind = 'store')
                """).ToListAsync(ct);

            var orgTitle = refRows.FirstOrDefault(r => r.Id == orgId && r.Kind == "organization")?.Title;
            if (orgTitle is null)
                return ValidationError("orgId", "Організацію (ФОП) не знайдено.");

            var storeTitle = refRows.FirstOrDefault(r => r.Id == req.StoreId && r.Kind == "store")?.Title;
            if (storeTitle is null)
                return ValidationError("storeId", "Склад не знайдено.");

            PickupOrderRow? pickupOrder = null;
            Guid[] reservedOrderProductIds = [];
            if (orderRef is not null)
            {
                Guid? parsedOrderGuid = Guid.TryParse(orderRef, out var g) ? g : null;
                pickupOrder = (await db.Database.SqlQuery<PickupOrderRow>($"""
                    SELECT id, number, status, payment_status, delivery_method, refunded_amount, customer_name, customer_phone
                    FROM ordering.orders
                    WHERE number = {orderRef} OR ({parsedOrderGuid}::uuid IS NOT NULL AND id = {parsedOrderGuid}::uuid)
                    FOR UPDATE
                    """).ToListAsync(ct)).SingleOrDefault();

                if (pickupOrder is null)
                    return ValidationError("orderNumber", $"Замовлення «{orderRef}» не знайдено.");
                if (!string.Equals(pickupOrder.DeliveryMethod, "Pickup", StringComparison.OrdinalIgnoreCase))
                    return Conflict($"Замовлення {pickupOrder.Number} оформлено з доставкою, а не самовивозом.");
                if (pickupOrder.Status == "Cancelled")
                    return Conflict($"Замовлення {pickupOrder.Number} скасовано і не може бути видане через касу.");
                if (pickupOrder.Status == "Completed")
                    return Conflict($"Замовлення {pickupOrder.Number} уже завершено.");
                if (pickupOrder.Status == "Shipped")
                    return Conflict($"Замовлення {pickupOrder.Number} уже відвантажено зі складу — завершіть його у картці замовлення.");
                if (pickupOrder.Status == "Paid")
                    return Conflict($"Замовлення {pickupOrder.Number} уже оплачене — завершіть видачу у картці замовлення, щоб уникнути подвійної оплати.");
                if (pickupOrder.Status is not ("New" or "AwaitingConfirmation" or "Confirmed" or "AwaitingPayment" or "ReadyForPickup"))
                    return Conflict($"Замовлення {pickupOrder.Number} перебуває в статусі, у якому його не можна видати через касу.");
                if (pickupOrder.PaymentStatus is "Succeeded" or "PartiallyRefunded" or "Refunded"
                    || pickupOrder.PaymentStatus is not ("NotRequired" or "Pending" or "Failed")
                    || pickupOrder.RefundedAmount > 0m)
                    return Conflict($"Замовлення {pickupOrder.Number} уже оплачене або має повернення — завершіть видачу у картці замовлення, щоб уникнути подвійної оплати.");

                var hasExistingPaymentOrRefund = await db.Database.SqlQuery<int>($"""
                    SELECT 1 AS "Value"
                    FROM ordering.order_refunds
                    WHERE order_id = {pickupOrder.Id} AND status <> 'Failed'
                    UNION ALL
                    SELECT 1 AS "Value"
                    FROM ordering.order_manual_payments
                    WHERE order_id = {pickupOrder.Id}
                    LIMIT 1
                    """).AnyAsync(ct);
                if (hasExistingPaymentOrRefund)
                    return Conflict($"За замовленням {pickupOrder.Number} уже зафіксовано оплату або повернення.");

                var alreadyConsumed = await db.Database.SqlQuery<int>($"""
                    SELECT 1 AS "Value"
                    FROM catalog.stock_reservations
                    WHERE order_id = {pickupOrder.Id} AND consumed AND quantity > 0
                    LIMIT 1
                    """).AnyAsync(ct);
                if (alreadyConsumed)
                    return Conflict($"Залишки за замовленням {pickupOrder.Number} уже списано зі складу — завершіть видачу у картці замовлення.");

                var existingPosForOrder = await db.Database.SqlQuery<string>($"""
                    SELECT number AS "Value"
                    FROM accounting.documents
                    WHERE source_account = 'polivalko-native'
                      AND entity_type = 'invoice'
                      AND kind = 'out'
                      AND status = 'posted'
                      AND details->>'origin' = 'pos'
                      AND details->'pos'->>'orderId' = {pickupOrder.Id.ToString()}
                    LIMIT 1
                    """).SingleOrDefaultAsync(ct);
                if (existingPosForOrder is not null)
                    return Conflict($"Замовлення {pickupOrder.Number} уже видано чеком {existingPosForOrder}.");

                reservedOrderProductIds = await db.Database.SqlQuery<Guid>($"""
                    SELECT DISTINCT product_id AS "Value"
                    FROM catalog.stock_reservations
                    WHERE order_id = {pickupOrder.Id} AND NOT released AND NOT consumed
                    """).ToArrayAsync(ct);
            }

            // POS-only staff use the configured defaults. Never accept an account override from them.
            if (!await http.HasStaffPermissionAsync(PermissionKeys.AccountingPay, ct))
                req = req with { CashAccountId = null, BankAccountId = null };

            AccountLockInfo? cashAccount = null;
            if (req.CashAmount > 0)
            {
                cashAccount = await ResolveMoneyAccountAsync(db, orgId, "cash", req.CashAccountId, today, ct);
                if (cashAccount is null)
                    return Conflict($"В організації «{orgTitle}» не знайдено активної готівкової каси на дату {today:dd.MM.yyyy}. Додайте касу в розділі «Каси й рахунки».");
            }

            AccountLockInfo? bankAccount = null;
            if (req.CardAmount > 0)
            {
                bankAccount = await ResolveMoneyAccountAsync(db, orgId, "bank", req.BankAccountId, today, ct);
                if (bankAccount is null)
                    return Conflict($"В організації «{orgTitle}» не знайдено активного банківського рахунку на дату {today:dd.MM.yyyy}. Додайте рахунок в розділі «Каси й рахунки».");
            }

            var partner = await ResolveOrCreatePartnerAsync(db, req.PartnerId, audit, ct);
            if (partner is null)
                return ValidationError("partnerId", "Обраного контрагента не знайдено.");
            if (req.DebtAmount > 0m && string.Equals(partner.Title.Trim(), WalkInPartnerName, StringComparison.OrdinalIgnoreCase))
                return ValidationError("partnerId", "Продаж у борг заборонено для «Кінцевого споживача». Оберіть клієнта з бази.");

            GiftCertificateLockRow? redeemedCert = null;
            if (req.GiftCertificateAmount > 0m && certCode is not null)
            {
                redeemedCert = (await db.Database.SqlQuery<GiftCertificateLockRow>($"""
                    SELECT id, code, remaining_amount, status, expires_on
                    FROM accounting.gift_certificates
                    WHERE lower(code) = lower({certCode})
                    FOR UPDATE
                    """).ToListAsync(ct)).SingleOrDefault();
                if (redeemedCert is null)
                    return ValidationError("giftCertificateCode", $"Подарунковий сертифікат «{certCode}» не знайдено.");
                if (redeemedCert.Status == "cancelled")
                    return Conflict($"Сертифікат «{redeemedCert.Code}» анульовано.");
                if (redeemedCert.Status == "redeemed" || redeemedCert.RemainingAmount <= 0m)
                    return Conflict($"Сертифікат «{redeemedCert.Code}» уже повністю використано.");
                if (redeemedCert.ExpiresOn is { } certExp && certExp < today)
                    return Conflict($"Термін дії сертифіката «{redeemedCert.Code}» закінчився ({certExp:dd.MM.yyyy}).");
                if (req.GiftCertificateAmount > redeemedCert.RemainingAmount)
                    return Conflict($"Сума списання ({req.GiftCertificateAmount.ToString("N2", PosUkCulture)} грн) перевищує залишок сертифіката «{redeemedCert.Code}» ({redeemedCert.RemainingAmount.ToString("N2", PosUkCulture)} грн).");
                certCode = redeemedCert.Code;
            }

            var resolvedShiftId = req.ShiftId is { } explicitShift && explicitShift != Guid.Empty
                ? explicitShift
                : await PosOperationsEndpoints.FindOpenShiftIdAsync(db, orgId, req.StoreId, register?.Id, ct);

            var distinctProductIds = computedLines.Select(l => l.ProductId).Distinct().ToArray();
            var products = await db.Database.SqlQuery<ProductCatalogRow>($"""
                SELECT id, coalesce(nullif(display_name, ''), name) AS name, sku
                FROM catalog.products
                WHERE id = ANY({distinctProductIds}) AND NOT is_archived
                """).ToDictionaryAsync(p => p.Id, ct);

            if (products.Count != distinctProductIds.Length)
            {
                var hasArchived = await db.Database.SqlQuery<int>($"""
                    SELECT 1 AS "Value" FROM catalog.products WHERE id = ANY({distinctProductIds}) AND is_archived
                    """).AnyAsync(ct);
                return ValidationError("lines", hasArchived
                    ? "Архівні товари не можна продавати через касу."
                    : "Один із товарів не знайдено в каталозі.");
            }

            // Acquire all product_stock locks upfront in deterministic global order to prevent AB-BA deadlocks across orgs and pickup orders.
            var allLockProductIds = distinctProductIds
                .Concat(reservedOrderProductIds)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();
            await reservations.LockAsync(allLockProductIds, ct);

            // If fulfilling an online pickup order, release its active stock reservations BEFORE checking/deducting stock
            // so stock is deducted ONCE by this POS sale and can never be double-deducted later.
            if (pickupOrder is not null)
            {
                await reservations.ReleaseAsync(pickupOrder.Id, ct);
                await db.SaveChangesAsync(ct);
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE catalog.stock_reservations
                    SET consumed = true, released = true
                    WHERE order_id = {pickupOrder.Id}
                    """, ct);
            }

            // Aggregate needed quantity per product and determine stock owner org on the selected store.
            var neededByProduct = computedLines
                .GroupBy(l => l.ProductId)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

            var whCandidates = await db.Database.SqlQuery<WarehouseStockCandidate>($"""
                SELECT org_id, product_id, quantity
                FROM accounting.warehouse_stock
                WHERE store_id = {req.StoreId} AND product_id = ANY({distinctProductIds})
                """).ToListAsync(ct);

            var catStocks = await db.Database.SqlQuery<CatalogStockRow>($"""
                SELECT product_id, quantity, reserved_quantity, warehouse_org_id, warehouse_store_id
                FROM catalog.product_stock
                WHERE product_id = ANY({distinctProductIds})
                """).ToDictionaryAsync(s => s.ProductId, ct);

            var whByProduct = whCandidates
                .GroupBy(w => w.ProductId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var warehouseAssignments = new Dictionary<Guid, List<(Guid ProductId, decimal Qty)>>();
            var unlinkedDeductions = new List<(Guid ProductId, decimal Qty)>();

            foreach (var (productId, needed) in neededByProduct.OrderBy(kv => kv.Key))
            {
                var productTitle = products[productId].Name;
                var candidates = whByProduct.GetValueOrDefault(productId, []);
                catStocks.TryGetValue(productId, out var catStock);

                Guid? chosenStockOrg = null;
                decimal? availableFor(WarehouseStockCandidate c) =>
                    c.Quantity - (catStock is not null && catStock.WarehouseOrgId == c.OrgId && catStock.WarehouseStoreId == req.StoreId
                        ? catStock.ReservedQuantity : 0m);

                // Priority: 1) Selling FOP's own stock on store, 2) Product's linked shop warehouse org on store,
                // 3) Default shared warehouse org on store, 4) Any org with sufficient stock on store.
                var own = candidates.SingleOrDefault(c => c.OrgId == orgId);
                if (own is not null && availableFor(own) >= needed)
                {
                    chosenStockOrg = own.OrgId;
                }
                else if (catStock?.WarehouseStoreId == req.StoreId && catStock.WarehouseOrgId is { } linkedOrgId
                    && candidates.SingleOrDefault(c => c.OrgId == linkedOrgId) is { } linkedRow
                    && availableFor(linkedRow) >= needed)
                {
                    chosenStockOrg = linkedRow.OrgId;
                }
                else if (defaultWh?.StoreId == req.StoreId
                    && candidates.SingleOrDefault(c => c.OrgId == defaultWh.OrgId) is { } defaultRow
                    && availableFor(defaultRow) >= needed)
                {
                    chosenStockOrg = defaultRow.OrgId;
                }
                else
                {
                    var anyEnough = candidates
                        .OrderByDescending(c => availableFor(c))
                        .ThenBy(c => c.OrgId)
                        .FirstOrDefault(c => availableFor(c) >= needed);
                    if (anyEnough is not null)
                    {
                        chosenStockOrg = anyEnough.OrgId;
                    }
                }

                if (chosenStockOrg is { } stockOrg)
                {
                    if (!warehouseAssignments.TryGetValue(stockOrg, out var list))
                    {
                        list = [];
                        warehouseAssignments[stockOrg] = list;
                    }
                    list.Add((productId, needed));
                }
                else if (catStock is not null && catStock.WarehouseStoreId is null && candidates.All(c => c.Quantity <= 0)
                    && catStock.Quantity - catStock.ReservedQuantity >= needed)
                {
                    unlinkedDeductions.Add((productId, needed));
                }
                else
                {
                    var bestAvail = candidates.Count > 0
                        ? candidates.Max(c => Math.Max(0m, availableFor(c) ?? 0m))
                        : catStock is not null && catStock.WarehouseStoreId is null
                            ? Math.Max(0m, catStock.Quantity - catStock.ReservedQuantity)
                            : 0m;
                    return Conflict($"Недостатньо товару «{productTitle}» на складі «{storeTitle}». Доступно {bestAvail.ToString("0.###", PosUkCulture)}.");
                }
            }

            // Build document payload compatible with AccountingEntry / InvoiceWorkflow / printDocuments.
            var positions = computedLines.Select(l => new
            {
                product = new { id = l.ProductId, title = products[l.ProductId].Name, sku = products[l.ProductId].Sku },
                store = new { external_id = req.StoreId.ToString(), title = storeTitle },
                quantity = l.Quantity,
                price = l.NetPrice,
                listPrice = l.ListPrice,
                total = l.LineTotal,
            }).ToList();

            var draftRequest = new NewDraft(
                req.Id,
                partner.Id,
                "out",
                number,
                today,
                orgId.ToString(),
                req.StoreId.ToString(),
                computedLines.Select(l => new NewLine(l.ProductId, l.Quantity, l.NetPrice)).ToList());

            var stockOrgsMap = warehouseAssignments
                .SelectMany(kv => kv.Value.Select(item => new KeyValuePair<string, Guid>(item.ProductId.ToString(), kv.Key)))
                .ToDictionary(kv => kv.Key, kv => kv.Value);
            var unlinkedDeductionsMap = unlinkedDeductions
                .ToDictionary(item => item.ProductId.ToString(), item => item.Qty);

            var detailsJson = JsonSerializer.Serialize(new
            {
                origin = "pos",
                request = draftRequest,
                products = positions,
                pos = new
                {
                    registerId = register?.Id,
                    registerLabel = register?.Label,
                    fiscalNumber = register?.FiscalNumber,
                    shiftId = resolvedShiftId,
                    cashAmount = req.CashAmount,
                    cardAmount = req.CardAmount,
                    debtAmount = req.DebtAmount,
                    giftCertificateCode = certCode,
                    giftCertificateAmount = req.GiftCertificateAmount,
                    cashAccountId = cashAccount?.Id,
                    bankAccountId = bankAccount?.Id,
                    subtotal,
                    discountPercent = req.DiscountPercent,
                    discountAmount,
                    issueFiscalReceipt = req.IssueFiscalReceipt,
                    comment = trimmedComment,
                    orderId = pickupOrder?.Id,
                    orderNumber = pickupOrder?.Number,
                    createdAt = now,
                    stockOrgs = stockOrgsMap.Count > 0 ? stockOrgsMap : null,
                    unlinkedDeductions = unlinkedDeductionsMap.Count > 0 ? unlinkedDeductionsMap : null,
                },
            });

            var insertedDoc = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.documents(
                    id, source_account, source_id, entity_type, kind, number, day, status,
                    organization_id, organization, store_ids, partner_ref, partner_title,
                    currency, total, details, native_partner_id, native_org_id, native_store_id)
                VALUES(
                    {req.Id}, 'polivalko-native', {req.Id.ToString()}, 'invoice', 'out', {number}, {today}, 'posted',
                    {orgId.ToString()}, {orgTitle}, ARRAY[{req.StoreId.ToString()}], {partner.SourceId}, {partner.Title},
                    'UAH', {total}, {detailsJson}::jsonb, {partner.Id}, {orgId}, {req.StoreId})
                ON CONFLICT (id) DO NOTHING
                """, ct);

            if (insertedDoc == 0)
                return Conflict("Продаж із таким ідентифікатором уже існує.");

            // Deduct warehouse stock atomically in deterministic order.
            var totalSynced = 0;
            foreach (var stockOrg in warehouseAssignments.Keys.OrderBy(k => k))
            {
                var items = warehouseAssignments[stockOrg].OrderBy(x => x.ProductId).ToList();
                var ids = items.Select(x => x.ProductId).ToArray();
                var lockConflict = await StockPosting.LockAsync(db, reservations, stockOrg, req.StoreId, ids, today,
                    "Дата продажу передує початковому залишку на цьому складі.", ct);
                if (lockConflict is not null) return Conflict(lockConflict);

                var currentQty = await StockPosting.QuantitiesAsync(db, stockOrg, req.StoreId, ids, ct);
                var currentReserved = await StockPosting.ReservedAsync(db, stockOrg, req.StoreId, ids, ct);
                foreach (var (productId, qty) in items)
                {
                    var avail = currentQty.GetValueOrDefault(productId) - currentReserved.GetValueOrDefault(productId);
                    if (avail < qty)
                        return Conflict($"Недостатньо товару «{products[productId].Name}» на складі «{storeTitle}». Доступно {Math.Max(0m, avail).ToString("0.###", PosUkCulture)}.");
                }

                var deltas = items.Select(x => -x.Qty).ToArray();
                var (applied, synced) = await StockPosting.ApplyAsync(db, req.Id, stockOrg, req.StoreId, ids, deltas, ct);
                if (!applied) return Conflict(StockPosting.ShopConflict);
                totalSynced += synced;
            }

            if (unlinkedDeductions.Count > 0)
            {
                var orderedUnlinked = unlinkedDeductions.OrderBy(x => x.ProductId).ToList();
                var unlinkedIds = orderedUnlinked.Select(x => x.ProductId).ToArray();
                var unlinkedQtys = orderedUnlinked.Select(x => x.Qty).ToArray();
                var updated = await db.Database.ExecuteSqlAsync($"""
                    UPDATE catalog.product_stock ps
                    SET quantity = ps.quantity - u.qty, updated_at = now()
                    FROM unnest({unlinkedIds}, {unlinkedQtys}) AS u(product_id, qty)
                    WHERE ps.product_id = u.product_id
                      AND ps.warehouse_store_id IS NULL
                      AND ps.quantity - u.qty >= ps.reserved_quantity
                    """, ct);
                if (updated != orderedUnlinked.Count)
                {
                    var failedItem = orderedUnlinked.FirstOrDefault(x =>
                        !catStocks.TryGetValue(x.ProductId, out var cs)
                        || cs.WarehouseStoreId is not null
                        || cs.Quantity - x.Qty < cs.ReservedQuantity);
                    var failedId = failedItem.ProductId != Guid.Empty ? failedItem.ProductId : orderedUnlinked[0].ProductId;
                    return Conflict($"Недостатньо товару «{products[failedId].Name}» в каталозі.");
                }
                totalSynced += updated;
            }

            if (totalSynced > 0)
            {
                outbox.Enqueue(new StockAvailabilityChanged());
            }

            // Record payments in invoice_payments + money_transactions on the FOP's accounts.
            var staffName = http.User.StaffName();
            if (req.CashAmount > 0 && cashAccount is not null)
            {
                await RecordPosMoneyMovementAsync(
                    db, req.Id, today, req.CashAmount, isInflow: true, "cash", cashAccount,
                    "Оплата від клієнта", $"{number} (Готівка)", staffName, ct);
            }

            if (req.CardAmount > 0 && bankAccount is not null)
            {
                await RecordPosMoneyMovementAsync(
                    db, req.Id, today, req.CardAmount, isInflow: true, "bank", bankAccount,
                    "Оплата від клієнта", $"{number} (Картка)", staffName, ct);
            }

            if (redeemedCert is not null && req.GiftCertificateAmount > 0m)
            {
                var nextRemaining = redeemedCert.RemainingAmount - req.GiftCertificateAmount;
                var nextStatus = nextRemaining == 0m ? "redeemed" : "active";
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.gift_certificates
                    SET remaining_amount = {nextRemaining}, status = {nextStatus}
                    WHERE id = {redeemedCert.Id}
                    """, ct);

                var redemptionId = Guid.CreateVersion7(now);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.gift_certificate_redemptions(id, certificate_id, sale_document_id, amount, redeemed_at, redeemed_by)
                    VALUES ({redemptionId}, {redeemedCert.Id}, {req.Id}, {req.GiftCertificateAmount}, {now}, {staffName})
                    """, ct);
            }

            // Mark linked online pickup order as Completed + Paid without re-triggering stock consumption or duplicate fiscal receipt.
            if (pickupOrder is not null)
            {
                var pickupReason = $"Видано через касу ({number})";
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE ordering.orders
                    SET status = 'Completed', payment_status = 'Succeeded'
                    WHERE id = {pickupOrder.Id}
                    """, ct);

                var changeId = Guid.CreateVersion7(now);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO ordering.order_status_changes(id, order_id, "from", "to", at, by, reason)
                    VALUES ({changeId}, {pickupOrder.Id}, {pickupOrder.Status}, 'Completed', {now}, {staffName}, {pickupReason})
                    """, ct);

                audit.Record("order.status_changed", "Order", pickupOrder.Number, new
                {
                    from = pickupOrder.Status,
                    to = "Completed",
                    reason = pickupReason,
                    posDocumentId = req.Id,
                    posNumber = number,
                });
            }

            audit.Record("pos.sale_completed", "AccountingDocument", req.Id.ToString(), new
            {
                number,
                subtotal,
                discountPercent = req.DiscountPercent,
                discountAmount,
                total,
                req.CashAmount,
                req.CardAmount,
                req.DebtAmount,
                giftCertificateCode = certCode,
                req.GiftCertificateAmount,
                shiftId = resolvedShiftId,
                orgId,
                req.StoreId,
                registerId = register?.Id,
                req.IssueFiscalReceipt,
                orderNumber = pickupOrder?.Number,
            });

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            receiptGoods = computedLines.Select(l => new PosReceiptGood(
                string.IsNullOrWhiteSpace(products[l.ProductId].Sku) ? l.ProductId.ToString("N")[..8] : products[l.ProductId].Sku,
                products[l.ProductId].Name,
                l.Quantity,
                l.NetPrice)).ToList();

            var resultLines = computedLines.Select(l => new PosReturnLineDto(
                l.ProductId,
                products[l.ProductId].Name,
                products[l.ProductId].Sku,
                l.Quantity,
                l.NetPrice,
                l.LineTotal)).ToList();

            committedResult = new PosSaleResultDto(
                req.Id,
                number,
                today,
                total,
                req.CashAmount,
                req.CardAmount,
                orgId,
                orgTitle,
                req.StoreId,
                storeTitle,
                partner.Id,
                partner.Title,
                register?.Id,
                req.IssueFiscalReceipt,
                FiscalReceipt: null,
                FiscalError: null,
                Subtotal: subtotal,
                DiscountPercent: req.DiscountPercent,
                DiscountAmount: discountAmount,
                OrganizationTaxId: orgTaxIds.GetValueOrDefault(orgId),
                OrderNumber: pickupOrder?.Number,
                CreatedAt: now,
                Lines: resultLines,
                PartnerPhone: partner.Phone,
                DebtAmount: req.DebtAmount,
                GiftCertificateCode: certCode,
                GiftCertificateAmount: req.GiftCertificateAmount,
                ShiftId: resolvedShiftId);
        }

        if (!req.IssueFiscalReceipt || register is null)
        {
            return Results.Ok(committedResult);
        }

        var (fiscalReceipt, fiscalError) = await TryIssueAndPersistFiscalReceiptAsync(
            db, fiscalPos, audit, req.Id, number, register, receiptGoods,
            req.CashAmount, req.CardAmount, req.GiftCertificateAmount, req.DebtAmount, isReturn: false, ct);

        return Results.Ok(committedResult with
        {
            FiscalReceipt = fiscalReceipt,
            FiscalError = fiscalError,
        });
    }

    private static async Task<IResult> RetryFiscalizeAsync(
        Guid id,
        PoliValkoDbContext db,
        IFiscalPosService fiscalPos,
        IAuditLog audit,
        CancellationToken ct)
    {
        if (!InFlightFiscalizations.TryAdd(id, 0))
            return Conflict("Фіскалізація цього чека вже виконується. Зачекайте кілька секунд.");

        try
        {
            var registers = await fiscalPos.ListPosRegistersAsync(ct);
            ExistingPosDocRow existing;
            PosSaleResultDto current;
            PosRegisterInfo register;
            IReadOnlyList<PosReceiptGood> goods;

            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                var locked = await LoadExistingPosSaleAsync(db, id, forUpdate: true, ct);
                if (locked is null) return Results.NotFound();
                if (locked.Status != "posted")
                    return Conflict("Фіскалізація можлива лише для проведеного продажу.");

                var storeTitle = await db.Database.SqlQuery<string>(
                    $"SELECT title AS \"Value\" FROM accounting.references WHERE id = {locked.StoreId}").SingleAsync(ct);
                var orgTaxIds = await LoadOrgTaxIdsAsync(db, ct);

                current = ToSaleResult(locked, storeTitle, orgTaxIds.GetValueOrDefault(locked.OrgId));
                if (!string.IsNullOrWhiteSpace(current.FiscalReceipt?.FiscalCode))
                {
                    await tx.CommitAsync(ct);
                    return Results.Ok(current);
                }

                var hasPostedReturns = await db.Database.SqlQuery<int>($"""
                    SELECT 1 AS "Value"
                    FROM accounting.sales_ledger
                    WHERE parent_document_id = {id}
                      AND doc_kind = 'return'
                    LIMIT 1
                    """).AnyAsync(ct);
                if (hasPostedReturns)
                    return Conflict("За цим продажем уже оформлено повернення — дофіскалізація продажу заблокована.");

                if (current.DebtAmount > 0m)
                {
                    var saleIdText = id.ToString();
                    var hasDebtRepayment = await db.Database.SqlQuery<int>($"""
                        SELECT 1 AS "Value"
                        FROM accounting.pos_debt_repayments r
                        WHERE jsonb_typeof(r.allocations) = 'array'
                          AND EXISTS (
                              SELECT 1
                              FROM jsonb_array_elements(r.allocations) AS a
                              WHERE a->>'itemKind' = 'invoice'
                                AND a->>'itemId' = {saleIdText}
                          )
                        LIMIT 1
                        """).AnyAsync(ct);
                    if (hasDebtRepayment || current.CashAmount + current.CardAmount + current.GiftCertificateAmount <= 0m)
                        return Conflict("Продаж у борг фіскалізується під час погашення боргу, щоб не задвоїти суму в ДПС.");
                }

                PosRegisterInfo? resolvedRegister = null;
                if (current.RegisterId is { } registerId && registerId != Guid.Empty)
                {
                    resolvedRegister = registers.SingleOrDefault(r => r.Id == registerId);
                    if (resolvedRegister is null)
                        return Conflict("ПРРО, з якого оформлювався продаж, більше не знайдено.");
                    if (resolvedRegister.OrgId != locked.OrgId)
                        return Conflict("Прив’язаний до чека ПРРО тепер належить іншому ФОПу. Фіскалізацію заблоковано.");
                }
                else
                {
                    resolvedRegister = ResolvePosFallbackRegister(registers, locked.OrgId);
                    if (resolvedRegister is null)
                        return Conflict("Для ФОПа цього продажу не знайдено активного касового ПРРО для передачі чека в ДПС.");
                }

                if (!resolvedRegister.Enabled)
                    return Conflict($"ПРРО «{resolvedRegister.Label}» вимкнено. Увімкніть його в налаштуваннях ПРРО.");

                goods = ExtractGoodsFromDetails(locked.Details);
                if (goods.Count == 0)
                    return Conflict("У документі відсутні товарні позиції для фіскалізації.");

                // Persist registerId + issueFiscalReceipt BEFORE calling Checkbox so a timeout/retry always targets the same PRRO.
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
                current.CashAmount, current.CardAmount, current.GiftCertificateAmount, current.DebtAmount, isReturn: false, ct);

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
