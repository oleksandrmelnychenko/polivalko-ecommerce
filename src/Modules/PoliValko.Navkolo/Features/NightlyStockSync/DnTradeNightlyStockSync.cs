using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Infrastructure.Sync;
using PoliValko.Navkolo.Integrations.NavkoloApi;
using PoliValko.SharedKernel;

namespace PoliValko.Navkolo.Features.NightlyStockSync;

/// <summary>
/// Temporary, strictly non-destructive nightly sync from DNTrade (while migrating off DNTrade).
/// Existing products: refreshes identifiers and stock quantity without changing editorial fields.
/// NEVER modifies existing product names, display_name, descriptions, images, attributes, categories, prices,
/// visibility, edited_at, or availability_mode.
/// New products (when ImportNewProducts is enabled): inserted as hidden (is_visible = false) with initial price &amp; stock.
/// Operations &amp; cashboxes (when SyncOperations is enabled): syncs rolling 14-day window of invoices, receipts,
/// customer returns, cash orders, bank payments, and partners into accounting.* without overwriting cleaned partner titles/merges,
/// and advances accounting.money_accounts balances by exact net deltas.
/// </summary>
internal sealed class DnTradeNightlyStockSync(
    PoliValkoDbContext db,
    DnTradeNightlyStockSettings settingsStore,
    IHttpClientFactory httpFactory,
    DnTradeRequestGate gate,
    IStorefrontCache storefront,
    TimeProvider time)
{
    private static readonly Guid FallbackUncategorizedId = Guid.Parse("01a1f3c0-0626-7154-bc16-2406ba950927");
    private const string SourceAccount = "valko-dntrade";
    private const int OperationsLookbackDays = 14;
    private const int DaytimeOperationsLookbackDays = 2;
    private const string InvoiceDocTypes = "1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19";
    private const string CashOrderDocTypes = "20,21,22,23,24,25,26,27,28,29,30";
    private const string BankPaymentDocTypes = "41,42,43,44,45,46,47,48,49";
    private static readonly string[] InvoiceStatuses = ["active", "deactivated", "deleted"];

    private sealed record DnTradeItem(
        string? ProductId,
        string Code,
        string? Sku,
        string Title,
        string? CategoryId,
        string? CategoryTitle,
        decimal Quantity,
        decimal Price);

    internal sealed record DnTradePartner(
        string SourceId,
        string Title,
        string? Kind,
        string RawJson);

    private sealed record DnTradeDocument(
        string SourceId,
        string EntityType,
        string? Kind,
        string? Number,
        DateOnly? Day,
        string? Status,
        string? OrganizationId,
        string? Organization,
        string[] StoreIds,
        string? PartnerRef,
        string? PartnerTitle,
        string? AgreementRef,
        string? Agreement,
        string? ParentRef,
        string? ParentKind,
        string? Currency,
        decimal? Total,
        string RawJson,
        decimal CashEffect,
        decimal BankEffect);

    private sealed record ExistingProductRow(
        Guid Id,
        string NavkoloId,
        string Slug,
        Guid CategoryId,
        decimal Stock);

    private sealed record ExistingPartnerRow(
        Guid Id,
        string SourceId);

    private sealed record ExistingDocumentRow(
        Guid Id,
        string SourceId,
        string EntityType,
        string? Kind,
        string? Status,
        string? OrganizationId,
        decimal? Total,
        string DetailsJson);

    private sealed record MoneyAccountSyncRow(
        Guid Id,
        string OrgSourceId,
        string Kind);

    private sealed record OperationsSyncStats(
        int PartnersCreated,
        int PartnersRefreshed,
        int DocsInserted,
        int DocsUpdated,
        int MoneyAccountsAdjusted);

    public async Task<SyncResult> RunAsync(CancellationToken ct)
    {
        var config = await settingsStore.ResolveAsync(ct);
        if (string.IsNullOrWhiteSpace(config.ApiKey))
        {
            throw new NavkoloUnavailableException("API-ключ DNTrade не налаштовано. Вставте ключ у налаштуваннях нічної синхронізації.");
        }

        var now = time.GetUtcNow();
        var kyivToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, ResolveKyivTimeZone()).DateTime);

        var pulled = await PullProductsAsync(config.ApiKey, config.StoreId, ct);
        if (pulled.Count < config.MinProductsGuard)
        {
            throw new NavkoloUnavailableException(
                $"DNTrade повернув лише {pulled.Count} товарів (мінімальний поріг безпеки: {config.MinProductsGuard}). Оновлення залишків зупинено.");
        }

        List<DnTradePartner>? pulledPartners = null;
        List<DnTradeDocument>? pulledDocs = null;
        if (config.SyncOperations)
        {
            pulledPartners = await PullPartnersAsync(config.ApiKey, ct);
            pulledDocs = await PullDocumentsAsync(config.ApiKey, kyivToday, OperationsLookbackDays, ct);
        }

        var openingRef = $"Нічна синхронізація DNTrade на {kyivToday:yyyy-MM-dd}";

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var exclusions = await ProductImportExclusions.LoadAsync(db, ct);
        foreach (var item in pulled.Values.ToArray())
        {
            if (exclusions.Contains(item.ProductId, item.Code, item.Sku, nightly: true))
                pulled.Remove(item.Code);
        }

        var existingRows = await db.Database.SqlQuery<ExistingProductRow>($"""
            SELECT p.id, p.navkolo_id, p.slug, p.category_id, coalesce(ps.quantity, 0) AS stock
            FROM catalog.products p
            LEFT JOIN catalog.product_stock ps ON ps.product_id = p.id
            """).ToListAsync(ct);

        var existingByCode = new Dictionary<string, ExistingProductRow>(existingRows.Count, StringComparer.Ordinal);
        var usedSlugs = new HashSet<string>(existingRows.Count + 64, StringComparer.Ordinal);
        foreach (var row in existingRows)
        {
            usedSlugs.Add(row.Slug);
            const string prefix = "dntrade-code:";
            if (row.NavkoloId.StartsWith(prefix, StringComparison.Ordinal))
            {
                var code = row.NavkoloId[prefix.Length..];
                existingByCode.TryAdd(code, row);
            }
        }

        // Majority-vote map from DNTrade category UUID -> catalog.categories.id using existing products
        var categoryVotes = new Dictionary<string, Dictionary<Guid, int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in pulled.Values)
        {
            if (item.CategoryId is not null && existingByCode.TryGetValue(item.Code, out var existing))
            {
                if (!categoryVotes.TryGetValue(item.CategoryId, out var counts))
                {
                    counts = [];
                    categoryVotes[item.CategoryId] = counts;
                }
                counts[existing.CategoryId] = counts.GetValueOrDefault(existing.CategoryId) + 1;
            }
        }

        Guid? fallbackCategoryId = null;
        if (config.ImportNewProducts)
        {
            var foundCat = await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value"
                FROM catalog.categories
                ORDER BY CASE WHEN id = {FallbackUncategorizedId} THEN 0 ELSE 1 END, sort_order
                LIMIT 1
                """).FirstOrDefaultAsync(ct);
            if (foundCat != Guid.Empty) fallbackCategoryId = foundCat;
        }

        var identifiersUpdated = await UpdateIdentifiersAsync(db,
            pulled.Values.Where(item => existingByCode.ContainsKey(item.Code))
                .Select(item => (item.Code, item.Sku)).ToArray(), ct);
        var stockUpdated = 0;
        var stockIncreased = 0;
        var stockDecreased = 0;
        var newCreated = 0;
        var skippedNew = 0;

        foreach (var item in pulled.Values)
        {
            if (existingByCode.TryGetValue(item.Code, out var existing))
            {
                if (existing.Stock == item.Quantity)
                {
                    continue;
                }

                if (item.Quantity > existing.Stock) stockIncreased++;
                else stockDecreased++;

                // SURGICAL: update ONLY quantity across the 3 synchronized stock tables.
                // Never touch product_prices, product_images, product_attributes, edited_at, or availability_mode.
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.warehouse_stock (org_id, store_id, product_id, quantity)
                    VALUES ({config.WarehouseOrgId}, {config.WarehouseStoreId}, {existing.Id}, {item.Quantity})
                    ON CONFLICT (org_id, store_id, product_id) DO UPDATE SET quantity = EXCLUDED.quantity
                    """, ct);

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.stock_openings (id, org_id, store_id, product_id, quantity, day, reference)
                    VALUES ({Guid.CreateVersion7()}, {config.WarehouseOrgId}, {config.WarehouseStoreId}, {existing.Id}, {item.Quantity}, {kyivToday}, {openingRef})
                    ON CONFLICT (org_id, store_id, product_id) DO UPDATE SET
                        quantity = EXCLUDED.quantity,
                        day = EXCLUDED.day,
                        reference = EXCLUDED.reference
                    """, ct);

                await db.Database.ExecuteSqlAsync($"""
                    UPDATE catalog.product_stock
                    SET quantity = {item.Quantity},
                        updated_at = {now}
                    WHERE product_id = {existing.Id}
                    """, ct);

                stockUpdated++;
            }
            else if (config.ImportNewProducts && fallbackCategoryId is { } defaultCatId)
            {
                var catId = item.CategoryId is not null && categoryVotes.TryGetValue(item.CategoryId, out var counts) && counts.Count > 0
                    ? counts.OrderByDescending(kv => kv.Value).First().Key
                    : defaultCatId;

                var productId = Guid.CreateVersion7();
                var navkoloId = $"dntrade-code:{item.Code}";
                var slug = BuildUniqueSlug(item.Title, item.Code, usedSlugs);
                var groupRef = item.CategoryTitle is { Length: > 100 } t ? t[..100] : item.CategoryTitle;

                // FK-safe order: products -> prices -> warehouse_stock -> stock_openings -> product_stock
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO catalog.products (
                        id, navkolo_id, source_code, sku, name, slug, category_id,
                        is_visible, created_at, navkolo_group_ref, updated_at, is_archived)
                    VALUES (
                        {productId}, {navkoloId}, {item.Code}, {item.Sku ?? item.Code}, {item.Title}, {slug}, {catId},
                        FALSE, {now}, {groupRef}, {now}, FALSE)
                    """, ct);

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO catalog.product_prices (product_id, amount, updated_at)
                    VALUES ({productId}, {item.Price}, {now})
                    """, ct);

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.warehouse_stock (org_id, store_id, product_id, quantity)
                    VALUES ({config.WarehouseOrgId}, {config.WarehouseStoreId}, {productId}, {item.Quantity})
                    ON CONFLICT (org_id, store_id, product_id) DO UPDATE SET quantity = EXCLUDED.quantity
                    """, ct);

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.stock_openings (id, org_id, store_id, product_id, quantity, day, reference)
                    VALUES ({Guid.CreateVersion7()}, {config.WarehouseOrgId}, {config.WarehouseStoreId}, {productId}, {item.Quantity}, {kyivToday}, {openingRef})
                    ON CONFLICT (org_id, store_id, product_id) DO UPDATE SET
                        quantity = EXCLUDED.quantity,
                        day = EXCLUDED.day,
                        reference = EXCLUDED.reference
                    """, ct);

                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO catalog.product_stock (
                        product_id, quantity, updated_at, reserved_quantity,
                        warehouse_org_id, warehouse_store_id, availability_mode)
                    VALUES (
                        {productId}, {item.Quantity}, {now}, 0.0,
                        {config.WarehouseOrgId}, {config.WarehouseStoreId}, {ProductAvailabilityModes.Auto})
                    """, ct);

                newCreated++;
            }
            else
            {
                skippedNew++;
            }
        }

        OperationsSyncStats? opsStats = null;
        if (config.SyncOperations && pulledPartners is not null && pulledDocs is not null)
        {
            opsStats = await SyncOperationsInTransactionAsync(pulledPartners, pulledDocs, kyivToday, ct);
        }

        await tx.CommitAsync(ct);

        if (identifiersUpdated + stockUpdated + newCreated > 0)
        {
            await storefront.InvalidateAsync([StorefrontTags.Catalog, StorefrontTags.Products, StorefrontTags.Collections, StorefrontTags.Stock], ct);
        }

        var newSummary = config.ImportNewProducts
            ? $"нових товарів: {newCreated} (приховані)"
            : $"нових пропущено: {skippedNew}";

        var opsSummary = opsStats is null
            ? "операції та каси: вимкнено"
            : $"операції (14 дн.): +{opsStats.DocsInserted} нових / {opsStats.DocsUpdated} оновлено, контрагентів: +{opsStats.PartnersCreated}, кас/рахунків скориговано: {opsStats.MoneyAccountsAdjusted}";

        return new SyncResult(
            $"DNTrade: товарів {pulled.Count}, оновлено кодів або артикулів {identifiersUpdated}, залишків оновлено {stockUpdated} (+{stockIncreased}/-{stockDecreased}), {newSummary}; {opsSummary}. Контент і ціни існуючих не змінювались.",
            []);
    }

    // Only archive rows are owned by this feed. Preserve the current SKU in the
    // database when DNTrade omits it, including edits made during the download.
    internal static Task<int> UpdateIdentifiersAsync(PoliValkoDbContext db,
        (string Code, string? Sku)[] items, CancellationToken ct)
    {
        if (items.Length == 0) return Task.FromResult(0);
        var codes = items.Select(i => i.Code).ToArray();
        var articles = items.Select(i => i.Sku?.Trim() ?? "").ToArray();
        return db.Database.ExecuteSqlAsync($"""
            UPDATE catalog.products AS p
            SET source_code = feed.code,
                sku = coalesce(nullif(feed.article, ''), p.sku),
                updated_at = now()
            FROM unnest({codes}::text[], {articles}::text[]) AS feed(code, article)
            WHERE p.navkolo_id = 'dntrade-code:' || feed.code
              AND (p.source_code IS DISTINCT FROM feed.code
                   OR (feed.article <> '' AND p.sku IS DISTINCT FROM feed.article))
            """, ct);
    }

    public async Task<SyncResult> RunOperationsOnlyAsync(int lookbackDays = DaytimeOperationsLookbackDays, CancellationToken ct = default)
    {
        var config = await settingsStore.ResolveAsync(ct);
        if (!config.Enabled || !config.SyncOperations)
        {
            return new SyncResult("DNTrade: синхронізацію операцій вимкнено в налаштуваннях.", []);
        }

        if (string.IsNullOrWhiteSpace(config.ApiKey))
        {
            throw new NavkoloUnavailableException("API-ключ DNTrade не налаштовано.");
        }

        var now = time.GetUtcNow();
        var kyivToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, ResolveKyivTimeZone()).DateTime);

        var pulledDocs = await PullDocumentsAsync(config.ApiKey, kyivToday, lookbackDays, ct);
        List<DnTradePartner> pulledPartners = [];
        var docPartnerRefs = pulledDocs
            .Select(d => d.PartnerRef)
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r!.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (docPartnerRefs.Length > 0)
        {
            var knownCount = await db.Database.SqlQuery<int>($"""
                SELECT count(DISTINCT lower(source_id))::int AS "Value"
                FROM accounting.partners
                WHERE source_account = {SourceAccount}
                  AND source_id IS NOT NULL
                  AND lower(source_id) = ANY({docPartnerRefs})
                """).SingleAsync(ct);

            if (knownCount < docPartnerRefs.Length)
            {
                pulledPartners = await PullPartnersAsync(config.ApiKey, ct);
            }
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"navkolo.inventory-sync"}, 0))", ct);

        var opsStats = await SyncOperationsInTransactionAsync(pulledPartners, pulledDocs, kyivToday, ct);

        await tx.CommitAsync(ct);

        return new SyncResult(
            $"DNTrade (оперативне оновлення {lookbackDays} дн.): +{opsStats.DocsInserted} нових / {opsStats.DocsUpdated} оновлено, контрагентів: +{opsStats.PartnersCreated}, кас/рахунків скориговано: {opsStats.MoneyAccountsAdjusted}.",
            []);
    }

    internal static async Task<(int Created, int Refreshed)> SyncPartnersAsync(
        PoliValkoDbContext db, List<DnTradePartner> pulledPartners, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"navkolo.partners"}, 0))", ct);
        var partnersCreated = 0;
        var partnersRefreshed = 0;
        if (pulledPartners.Count > 0)
        {
            var existingPartners = await db.Database.SqlQuery<ExistingPartnerRow>($"""
                SELECT id, source_id
                FROM accounting.partners
                WHERE source_account = {SourceAccount} AND source_id IS NOT NULL
                """).ToListAsync(ct);

            var partnerBySourceId = new Dictionary<string, Guid>(existingPartners.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var p in existingPartners)
            {
                partnerBySourceId.TryAdd(p.SourceId, p.Id);
            }

            foreach (var partner in pulledPartners)
            {
                if (partnerBySourceId.TryGetValue(partner.SourceId, out var existingId))
                {
                    // Preserve manually cleaned title, note, and merged_into; refresh raw JSON details only.
                    partnersRefreshed += await db.Database.ExecuteSqlAsync($"""
                        UPDATE accounting.partners
                        SET details = {partner.RawJson}::jsonb,
                            kind = COALESCE(kind, {partner.Kind})
                        WHERE id = {existingId} AND archived_at IS NULL
                        """, ct);
                }
                else
                {
                    var partnerId = Guid.CreateVersion7();
                    var inserted = await db.Database.ExecuteSqlAsync($"""
                        INSERT INTO accounting.partners (id, source_account, source_id, title, kind, details, source_title)
                        VALUES ({partnerId}, {SourceAccount}, {partner.SourceId}, {partner.Title}, {partner.Kind}, {partner.RawJson}::jsonb, {partner.Title})
                        ON CONFLICT DO NOTHING
                        """, ct);
                    if (inserted == 0) continue; // Excluded by the import trigger or already present.
                    partnerBySourceId[partner.SourceId] = partnerId;
                    partnersCreated++;
                }
            }
        }

        return (partnersCreated, partnersRefreshed);
    }

    private async Task<OperationsSyncStats> SyncOperationsInTransactionAsync(
        List<DnTradePartner> pulledPartners,
        List<DnTradeDocument> pulledDocs,
        DateOnly kyivToday,
        CancellationToken ct)
    {
        var (partnersCreated, partnersRefreshed) = await SyncPartnersAsync(db, pulledPartners, ct);
        var existingDocByKey = new Dictionary<(string SourceIdLower, string EntityType), ExistingDocumentRow>();
        if (pulledDocs.Count > 0)
        {
            var pulledIdsLower = pulledDocs
                .Select(d => d.SourceId.ToLowerInvariant())
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            var existingDocs = await db.Database.SqlQuery<ExistingDocumentRow>($"""
                SELECT id, source_id, entity_type, kind, status, organization_id, total, details::text AS details_json
                FROM accounting.documents
                WHERE source_account = {SourceAccount}
                  AND lower(source_id) = ANY({pulledIdsLower})
                """).ToListAsync(ct);

            foreach (var row in existingDocs)
            {
                existingDocByKey[(row.SourceId.ToLowerInvariant(), row.EntityType)] = row;
            }
        }

        var cashDeltaByOrg = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var bankDeltaByOrg = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var docsInserted = 0;
        var docsUpdated = 0;

        foreach (var doc in pulledDocs)
        {
            var key = (doc.SourceId.ToLowerInvariant(), doc.EntityType);
            if (existingDocByKey.TryGetValue(key, out var existing))
            {
                var (oldCash, oldBank, oldOrgId) = ComputeExistingMoneyEffect(existing);
                if (!string.IsNullOrWhiteSpace(oldOrgId))
                {
                    AddDelta(cashDeltaByOrg, oldOrgId, -oldCash);
                    AddDelta(bankDeltaByOrg, oldOrgId, -oldBank);
                }

                if (!string.IsNullOrWhiteSpace(doc.OrganizationId))
                {
                    AddDelta(cashDeltaByOrg, doc.OrganizationId, doc.CashEffect);
                    AddDelta(bankDeltaByOrg, doc.OrganizationId, doc.BankEffect);
                }

                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.documents
                    SET kind = {doc.Kind},
                        number = {doc.Number},
                        day = {doc.Day},
                        status = {doc.Status},
                        organization_id = {doc.OrganizationId},
                        organization = {doc.Organization},
                        store_ids = {doc.StoreIds},
                        partner_ref = {doc.PartnerRef},
                        partner_title = {doc.PartnerTitle},
                        agreement_ref = {doc.AgreementRef},
                        agreement = {doc.Agreement},
                        parent_ref = {doc.ParentRef},
                        parent_kind = {doc.ParentKind},
                        currency = {doc.Currency},
                        total = {doc.Total},
                        details = {doc.RawJson}::jsonb
                    WHERE id = {existing.Id}
                    """, ct);

                // register_product_lines, maintain_purchase_lines, maintain_product_last_costs,
                // sync_sales_ledger, and sync_dntrade_document_projections triggers fire automatically on INSERT & UPDATE.
                docsUpdated++;
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(doc.OrganizationId))
                {
                    AddDelta(cashDeltaByOrg, doc.OrganizationId, doc.CashEffect);
                    AddDelta(bankDeltaByOrg, doc.OrganizationId, doc.BankEffect);
                }

                var docId = Guid.CreateVersion7();
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.documents (
                        id, source_account, source_id, entity_type, kind, number, day, status,
                        organization_id, organization, store_ids, partner_ref, partner_title,
                        agreement_ref, agreement, parent_ref, parent_kind, currency, total, details)
                    VALUES (
                        {docId}, {SourceAccount}, {doc.SourceId}, {doc.EntityType}, {doc.Kind}, {doc.Number}, {doc.Day}, {doc.Status},
                        {doc.OrganizationId}, {doc.Organization}, {doc.StoreIds}, {doc.PartnerRef}, {doc.PartnerTitle},
                        {doc.AgreementRef}, {doc.Agreement}, {doc.ParentRef}, {doc.ParentKind}, {doc.Currency}, {doc.Total}, {doc.RawJson}::jsonb)
                    ON CONFLICT (source_account, source_id, entity_type) DO UPDATE SET
                        kind = EXCLUDED.kind,
                        number = EXCLUDED.number,
                        day = EXCLUDED.day,
                        status = EXCLUDED.status,
                        organization_id = EXCLUDED.organization_id,
                        organization = EXCLUDED.organization,
                        store_ids = EXCLUDED.store_ids,
                        partner_ref = EXCLUDED.partner_ref,
                        partner_title = EXCLUDED.partner_title,
                        agreement_ref = EXCLUDED.agreement_ref,
                        agreement = EXCLUDED.agreement,
                        parent_ref = EXCLUDED.parent_ref,
                        parent_kind = EXCLUDED.parent_kind,
                        currency = EXCLUDED.currency,
                        total = EXCLUDED.total,
                        details = EXCLUDED.details
                    """, ct);

                docsInserted++;
            }
        }

        // Apply net DNTrade cash & bank deltas to the single canonical money account per (org_id, kind),
        // matching accounting.money_ledger / expense_ledger / tax_income_register mapping.
        // Preserve opening_day so historical asOf balance queries and backdated native entries keep working.
        var accounts = await db.Database.SqlQuery<MoneyAccountSyncRow>($"""
            SELECT DISTINCT ON (a.org_id, a.kind)
                   a.id,
                   lower(r.source_id) AS org_source_id,
                   a.kind
            FROM accounting.money_accounts a
            JOIN accounting.references r
              ON r.id = a.org_id
             AND r.kind = 'organization'
             AND r.source_account = {SourceAccount}
             AND r.source_id IS NOT NULL
            WHERE NOT a.is_archived
            ORDER BY a.org_id, a.kind, a.id
            """).ToListAsync(ct);

        var accountsAdjusted = 0;
        foreach (var account in accounts)
        {
            var delta = account.Kind switch
            {
                "cash" => cashDeltaByOrg.GetValueOrDefault(account.OrgSourceId),
                "bank" => bankDeltaByOrg.GetValueOrDefault(account.OrgSourceId),
                _ => 0m,
            };
            delta = Math.Round(delta, 2, MidpointRounding.AwayFromZero);

            if (delta != 0m)
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE accounting.money_accounts
                    SET opening_balance = round(opening_balance + {delta}, 2)
                    WHERE id = {account.Id}
                    """, ct);
                accountsAdjusted++;
            }
        }

        return new OperationsSyncStats(partnersCreated, partnersRefreshed, docsInserted, docsUpdated, accountsAdjusted);
    }

    private async Task<Dictionary<string, DnTradeItem>> PullProductsAsync(string apiKey, string storeId, CancellationToken ct)
    {
        var http = httpFactory.CreateClient("DNTrade");
        var byCode = new Dictionary<string, DnTradeItem>(5200, StringComparer.Ordinal);
        const int limit = 100;

        for (var offset = 0; offset < 1_000_000; offset += limit)
        {
            var path = $"products/list?store_id={Uri.EscapeDataString(storeId)}&limit={limit}&offset={offset}";
            using var json = await SendAsync(http, HttpMethod.Post, path, apiKey, withEmptyJsonBody: true, "отримання залишків", ct);
            if (!json.RootElement.TryGetProperty("products", out var productsEl) || productsEl.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            var batchCount = 0;
            foreach (var p in productsEl.EnumerateArray())
            {
                batchCount++;
                var code = ReadString(p, "code")?.Trim();
                if (string.IsNullOrWhiteSpace(code)) continue;

                var titleRaw = ReadString(p, "title") ?? $"Товар {code}";
                var title = titleRaw.Trim();
                if (title.Length > 500) title = title[..500];

                var skuRaw = ReadString(p, "sku");
                var sku = string.IsNullOrWhiteSpace(skuRaw) ? null : skuRaw.Trim();
                if (sku is { Length: > 100 }) sku = sku[..100];

                string? catId = null;
                string? catTitle = null;
                if (p.TryGetProperty("category", out var catEl) && catEl.ValueKind == JsonValueKind.Object)
                {
                    catId = ReadString(catEl, "category_id");
                    catTitle = ReadString(catEl, "title");
                }

                var balance = ReadDecimal(p, "balance");
                var booked = ReadDecimal(p, "booked");
                var qty = Math.Max(0m, Math.Round(balance - booked, 3, MidpointRounding.AwayFromZero));
                var price = Math.Max(0m, Math.Round(ReadDecimal(p, "price"), 2, MidpointRounding.AwayFromZero));

                byCode[code] = new DnTradeItem(ReadString(p, "product_id"), code, sku, title, catId, catTitle, qty, price);
            }

            if (batchCount < limit)
            {
                break;
            }
        }

        return byCode;
    }

    private async Task<List<DnTradePartner>> PullPartnersAsync(string apiKey, CancellationToken ct)
    {
        var http = httpFactory.CreateClient("DNTrade");
        var byId = new Dictionary<string, DnTradePartner>(512, StringComparer.OrdinalIgnoreCase);
        const int limit = 100;

        for (var offset = 0; offset < 1_000_000; offset += limit)
        {
            var path = $"partners/list?limit={limit}&offset={offset}";
            using var json = await SendAsync(http, HttpMethod.Get, path, apiKey, withEmptyJsonBody: false, "отримання контрагентів", ct);
            if (!json.RootElement.TryGetProperty("partners", out var partnersEl) || partnersEl.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            var batchCount = 0;
            foreach (var p in partnersEl.EnumerateArray())
            {
                batchCount++;
                var srcId = ReadString(p, "external_id");
                if (string.IsNullOrWhiteSpace(srcId)) continue;

                var title = NormalizeSpaces(ReadString(p, "title") ?? srcId);
                if (string.IsNullOrWhiteSpace(title)) title = srcId;
                var kind = ReadString(p, "type");
                byId[srcId] = new DnTradePartner(srcId, title, kind, p.GetRawText());
            }

            if (batchCount < limit)
            {
                break;
            }
        }

        return [.. byId.Values];
    }

    private async Task<List<DnTradeDocument>> PullDocumentsAsync(string apiKey, DateOnly kyivToday, int lookbackDays, CancellationToken ct)
    {
        var http = httpFactory.CreateClient("DNTrade");
        var fromStr = $"{kyivToday.AddDays(-lookbackDays):yyyy-MM-dd} 00:00:00";
        var toStr = $"{kyivToday.AddDays(1):yyyy-MM-dd} 23:59:59";
        var byKey = new Dictionary<(string SourceIdLower, string EntityType), DnTradeDocument>();

        // 1. Invoices, receipts, customer returns across all 3 statuses (by document date + by modified date)
        foreach (var status in InvoiceStatuses)
        {
            await PullDocumentStreamAsync(http, apiKey, "invoices/list", InvoiceDocTypes, status, "from_date", "to_date", fromStr, toStr, MapInvoiceEntityType, byKey, ct);
            await PullDocumentStreamAsync(http, apiKey, "invoices/list", InvoiceDocTypes, status, "modified_from", "modified_to", fromStr, toStr, MapInvoiceEntityType, byKey, ct);
        }

        // 2. Cash orders (cashbox movements, incassations, expenses)
        await PullDocumentStreamAsync(http, apiKey, "cashorders/list", CashOrderDocTypes, null, "from_date", "to_date", fromStr, toStr, static _ => "cashOrder", byKey, ct);
        await PullDocumentStreamAsync(http, apiKey, "cashorders/list", CashOrderDocTypes, null, "modified_from", "modified_to", fromStr, toStr, static _ => "cashOrder", byKey, ct);

        // 3. Bank payments
        await PullDocumentStreamAsync(http, apiKey, "payments/list", BankPaymentDocTypes, null, "from_date", "to_date", fromStr, toStr, static _ => "bankPayment", byKey, ct);
        await PullDocumentStreamAsync(http, apiKey, "payments/list", BankPaymentDocTypes, null, "modified_from", "modified_to", fromStr, toStr, static _ => "bankPayment", byKey, ct);

        return [.. byKey.Values];
    }

    private async Task PullDocumentStreamAsync(
        HttpClient http,
        string apiKey,
        string endpoint,
        string docTypes,
        string? status,
        string fromParam,
        string toParam,
        string fromStr,
        string toStr,
        Func<string?, string> entityTypeMapper,
        Dictionary<(string SourceIdLower, string EntityType), DnTradeDocument> target,
        CancellationToken ct)
    {
        const int limit = 50;
        for (var offset = 0; offset < 1_000_000; offset += limit)
        {
            var qs = $"doc_types={Uri.EscapeDataString(docTypes)}&{fromParam}={Uri.EscapeDataString(fromStr)}&{toParam}={Uri.EscapeDataString(toStr)}&limit={limit}&offset={offset}";
            if (!string.IsNullOrWhiteSpace(status))
            {
                qs += $"&status={Uri.EscapeDataString(status)}";
            }

            using var json = await SendAsync(http, HttpMethod.Get, $"{endpoint}?{qs}", apiKey, withEmptyJsonBody: false, $"отримання документів ({endpoint})", ct);
            if (!json.RootElement.TryGetProperty("documents", out var docsEl) || docsEl.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            var batchCount = 0;
            foreach (var docEl in docsEl.EnumerateArray())
            {
                batchCount++;
                var parsed = ParseDocument(docEl, entityTypeMapper);
                if (parsed is null) continue;
                target[(parsed.SourceId.ToLowerInvariant(), parsed.EntityType)] = parsed;
            }

            if (batchCount < limit)
            {
                break;
            }
        }
    }

    private static DnTradeDocument? ParseDocument(JsonElement raw, Func<string?, string> entityTypeMapper)
    {
        var sourceId = ReadString(raw, "external_id");
        if (string.IsNullOrWhiteSpace(sourceId)) return null;

        var kind = ReadString(raw, "type");
        var entityType = entityTypeMapper(kind);
        var number = ReadString(raw, "number");
        var dateStr = ReadString(raw, "date");
        DateOnly? day = dateStr is { Length: >= 10 } && DateOnly.TryParseExact(dateStr[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;
        var status = ReadString(raw, "status");

        string? orgId = null;
        string? orgTitle = null;
        if (raw.TryGetProperty("organization", out var orgEl) && orgEl.ValueKind == JsonValueKind.Object)
        {
            orgId = NullIfEmpty(ReadString(orgEl, "external_id"));
            orgTitle = NullIfEmpty(ReadString(orgEl, "title"));
        }

        string? partnerRef = null;
        string? partnerTitle = null;
        if (raw.TryGetProperty("partner", out var partnerEl) && partnerEl.ValueKind == JsonValueKind.Object)
        {
            partnerRef = NullIfEmpty(ReadString(partnerEl, "external_id"));
            partnerTitle = NullIfEmpty(ReadString(partnerEl, "title"));
        }

        string? agreementRef = null;
        string? agreementTitle = null;
        if (raw.TryGetProperty("agreement", out var agrEl) && agrEl.ValueKind == JsonValueKind.Object)
        {
            agreementRef = NullIfEmpty(ReadString(agrEl, "external_id"));
            agreementTitle = NullIfEmpty(ReadString(agrEl, "title"));
        }

        string? parentRef = null;
        string? parentKind = null;
        if (raw.TryGetProperty("parent_document", out var parEl))
        {
            if (parEl.ValueKind == JsonValueKind.Object)
            {
                parentRef = NullIfEmpty(ReadString(parEl, "external_id") ?? ReadString(parEl, "id"));
                parentKind = NullIfEmpty(ReadString(parEl, "type"));
            }
            else if (parEl.ValueKind == JsonValueKind.String)
            {
                parentRef = NullIfEmpty(parEl.GetString());
            }
        }

        var currency = NullIfEmpty(ReadString(raw, "currency_iso"));
        var totalProp = entityType is "invoice" or "receipt" or "customerReturn" ? "total_price" : "total_sum";
        var total = ReadNullableDecimal(raw, totalProp);

        var stores = new SortedSet<string>(StringComparer.Ordinal);
        if (raw.TryGetProperty("products", out var prodsEl) && prodsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var line in prodsEl.EnumerateArray())
            {
                if (line.ValueKind == JsonValueKind.Object
                    && line.TryGetProperty("store", out var stEl)
                    && stEl.ValueKind == JsonValueKind.Object)
                {
                    var stId = NullIfEmpty(ReadString(stEl, "external_id"));
                    if (stId is not null) stores.Add(stId);
                }
            }
        }

        var (cashEffect, bankEffect) = ComputeMoneyEffect(entityType, kind, status, raw, total);
        return new DnTradeDocument(
            SourceId: sourceId,
            EntityType: entityType,
            Kind: kind,
            Number: number,
            Day: day,
            Status: status,
            OrganizationId: orgId,
            Organization: orgTitle,
            StoreIds: [.. stores],
            PartnerRef: partnerRef,
            PartnerTitle: partnerTitle,
            AgreementRef: agreementRef,
            Agreement: agreementTitle,
            ParentRef: parentRef,
            ParentKind: parentKind,
            Currency: currency,
            Total: total,
            RawJson: raw.GetRawText(),
            CashEffect: cashEffect,
            BankEffect: bankEffect);
    }

    private static string MapInvoiceEntityType(string? kind) =>
        kind switch
        {
            "cash" => "receipt",
            "back" => "customerReturn",
            _ => "invoice",
        };

    private static (decimal Cash, decimal Bank, string? OrgId) ComputeExistingMoneyEffect(ExistingDocumentRow existing)
    {
        if (string.IsNullOrWhiteSpace(existing.DetailsJson))
        {
            return (0m, 0m, existing.OrganizationId);
        }

        using var doc = JsonDocument.Parse(existing.DetailsJson);
        var root = doc.RootElement;
        var orgId = NullIfEmpty(existing.OrganizationId);
        if (orgId is null && root.TryGetProperty("organization", out var orgEl) && orgEl.ValueKind == JsonValueKind.Object)
        {
            orgId = NullIfEmpty(ReadString(orgEl, "external_id"));
        }

        var (cash, bank) = ComputeMoneyEffect(existing.EntityType, existing.Kind, existing.Status, root, existing.Total);
        return (cash, bank, orgId);
    }

    private static (decimal Cash, decimal Bank) ComputeMoneyEffect(
        string entityType,
        string? kind,
        string? status,
        JsonElement details,
        decimal? total)
    {
        if (!string.Equals(status, "active", StringComparison.OrdinalIgnoreCase))
        {
            return (0m, 0m);
        }

        // Only UAH documents adjust UAH cashbox/bank opening_balance (matches money_ledger / expense_ledger).
        var curIso = ReadString(details, "currency_iso")?.Trim();
        if (!string.IsNullOrEmpty(curIso)
            && !curIso.Equals("980", StringComparison.OrdinalIgnoreCase)
            && !curIso.Equals("UAH", StringComparison.OrdinalIgnoreCase)
            && !curIso.Equals("0", StringComparison.OrdinalIgnoreCase))
        {
            return (0m, 0m);
        }

        var tot = Math.Round(total ?? 0m, 2, MidpointRounding.AwayFromZero);
        if (tot == 0m) return (0m, 0m);

        switch (entityType)
        {
            case "receipt":
            {
                var pt = ReadString(details, "payment_type")?.ToLowerInvariant();
                if (pt == "cashless") return (0m, tot);
                if (pt == "mixed")
                {
                    var cashless = Math.Round(ReadDecimal(details, "cashless"), 2, MidpointRounding.AwayFromZero);
                    return (tot - cashless, cashless);
                }
                return (tot, 0m);
            }
            case "customerReturn":
            {
                var pt = ReadString(details, "payment_type")?.ToLowerInvariant();
                return pt == "cashless" ? (0m, -tot) : (-tot, 0m);
            }
            case "cashOrder":
            {
                var k = kind?.ToLowerInvariant();
                if (k is "in" or "in_start") return (tot, 0m);
                if (k is "correct" or "out" or "costs_out" or "advance") return (-tot, 0m);
                // other_cost is a P&L expense voucher in DNTrade and does not alter cashbox balance.
                return (0m, 0m);
            }
            case "bankPayment":
            {
                var k = kind?.ToLowerInvariant();
                if (k == "in") return (0m, tot);
                if (k is "out" or "salary" or "costs_out") return (0m, -tot);
                return (0m, 0m);
            }
            default:
                return (0m, 0m);
        }
    }

    private static void AddDelta(Dictionary<string, decimal> map, string orgId, decimal amount)
    {
        if (amount == 0m) return;
        map[orgId] = map.GetValueOrDefault(orgId) + amount;
    }

    private async Task<JsonDocument> SendAsync(
        HttpClient http,
        HttpMethod method,
        string path,
        string apiKey,
        bool withEmptyJsonBody,
        string actionDescription,
        CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await gate.WaitAsync(ct);
            using var request = new HttpRequestMessage(method, path);
            if (withEmptyJsonBody)
            {
                request.Content = JsonContent.Create(new { });
            }
            request.Headers.Add("ApiKey", apiKey);

            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 4)
            {
                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(61);
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 5, 125)), time, ct);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new NavkoloUnavailableException($"Помилка DNTrade (HTTP {(int)response.StatusCode}) під час {actionDescription}.");
            }

            var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (ReadDecimal(json.RootElement, "status") != 1m)
            {
                json.Dispose();
                throw new NavkoloUnavailableException($"DNTrade відхилив запит під час {actionDescription}. Перевірте ключ доступу.");
            }
            return json;
        }
    }

    private static string BuildUniqueSlug(string title, string code, HashSet<string> usedSlugs)
    {
        var baseSlug = Transliteration.ToSlug(title);
        if (baseSlug.Length > 220) baseSlug = baseSlug[..220].TrimEnd('-');
        var candidate = string.IsNullOrWhiteSpace(baseSlug) ? $"dntrade-{code}" : $"{baseSlug}-{code}";
        var suffix = 2;
        while (!usedSlugs.Add(candidate))
        {
            candidate = $"{(string.IsNullOrWhiteSpace(baseSlug) ? $"dntrade-{code}" : $"{baseSlug}-{code}")}-{suffix++}";
        }
        return candidate.Length <= 300 ? candidate : candidate[..300];
    }

    private static string NormalizeSpaces(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string? NullIfEmpty(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string? ReadString(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.GetRawText(),
            _ => null,
        };
    }

    private static decimal ReadDecimal(JsonElement obj, string prop) =>
        ReadNullableDecimal(obj, prop) ?? 0m;

    private static decimal? ReadNullableDecimal(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var n)) return n;
        if (el.ValueKind == JsonValueKind.String)
        {
            var raw = el.GetString()?.Trim().Replace(',', '.');
            if (!string.IsNullOrEmpty(raw)
                && decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }
        return null;
    }

    internal static TimeZoneInfo ResolveKyivTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"); }
        catch (TimeZoneNotFoundException)
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Kiev"); }
            catch (TimeZoneNotFoundException)
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById("FLE Standard Time"); }
                catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
            }
        }
    }
}
