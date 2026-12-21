using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Pricing;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Infrastructure.Sync;
using PoliValko.Infrastructure.Text;
using PoliValko.Infrastructure.Web;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Console.Products;

public sealed record CreateCatalogProductRequest(
    string Name,
    string Sku,
    Guid CategoryId,
    string? DisplayName = null,
    string? Slug = null,
    string? Brand = null,
    decimal? Price = null,
    decimal? OldPrice = null,
    string? Barcode = null,
    string? DescriptionHtml = null,
    string? VariantGroup = null,
    string? VariantLabel = null,
    string? AvailabilityMode = null,
    bool? IsVisible = null,
    IReadOnlyList<ProductAttributeDto>? Attributes = null,
    IReadOnlyList<Guid>? LabelIds = null,
    string? SeoTitle = null,
    string? SeoDescription = null,
    string? DeliveryRestriction = null);
public sealed record SetProductArchiveRequest(bool Archived);

internal static class ProductLifecycle
{
    private const decimal MaxPrice = 10_000_000m;

    private static readonly HashSet<string> BarcodeAttributeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "штрихкод", "штрих-код", "штрих код", "barcode", "ean", "ean-13", "ean13", "ean-8", "gtin", "upc",
    };

    public static async Task<Results<Created<Guid>, ValidationProblem>> CreateAsync(
        CreateCatalogProductRequest input,
        ClaimsPrincipal user,
        PoliValkoDbContext db,
        ISettingsStore settings,
        IRichTextSanitizer sanitizer,
        IAuditLog audit,
        IStorefrontCache storefront,
        TimeProvider time,
        CancellationToken ct)
    {
        var name = input.Name?.Trim();
        var sku = input.Sku?.Trim();
        var errors = new Dictionary<string, string[]>();
        if (name is not { Length: > 0 and <= 500 }) errors["name"] = ["Введіть назву до 500 символів."];
        if (sku is not { Length: > 0 and <= 100 } || sku.Any(char.IsControl)) errors["sku"] = ["Введіть артикул до 100 символів."];
        if (!await db.Set<Category>().AnyAsync(c => c.Id == input.CategoryId, ct))
            errors["categoryId"] = ["Оберіть категорію."];

        CatalogConsoleValidation.CheckLength(errors, "displayName", input.DisplayName, 500);
        CatalogConsoleValidation.CheckLength(errors, "variantGroup", input.VariantGroup, 100);
        CatalogConsoleValidation.CheckLength(errors, "variantLabel", input.VariantLabel, 100);
        CatalogConsoleValidation.CheckLength(errors, "seoTitle", input.SeoTitle, 200);
        CatalogConsoleValidation.CheckLength(errors, "seoDescription", input.SeoDescription, 500);
        CatalogConsoleValidation.CheckLength(errors, "barcode", input.Barcode, 100);

        var price = input.Price ?? 0m;
        if (input.Price is { } pVal && (pVal < 0m || pVal > MaxPrice || decimal.Round(pVal, 2) != pVal))
            errors["price"] = ["Ціна має бути від 0 до 10 000 000 грн (до 2 знаків після коми)."];

        decimal? oldPrice = input.OldPrice;
        if (oldPrice is { } opVal)
        {
            if (opVal <= 0m || opVal > MaxPrice || decimal.Round(opVal, 2) != opVal)
                errors["oldPrice"] = ["Стара ціна має бути більшою за 0 (до 2 знаків після коми)."];
            else if (opVal <= price)
                errors["oldPrice"] = ["Стара ціна має бути більшою за поточну ціну продажу."];
        }

        if (input.DeliveryRestriction is { } restriction && !DeliveryRestrictions.IsValid(restriction))
            errors["deliveryRestriction"] = ["Оберіть доступний режим доставки."];

        var normalizedMode = string.IsNullOrWhiteSpace(input.AvailabilityMode)
            ? ProductAvailabilityModes.Auto
            : input.AvailabilityMode.Trim().ToLowerInvariant();
        if (!ProductAvailabilityModes.IsValid(normalizedMode))
            errors["availabilityMode"] = [$"Допустимі режими: {string.Join(", ", ProductAvailabilityModes.All)}."];

        var customSlug = CatalogConsoleValidation.NullIfEmpty(input.Slug)?.ToLowerInvariant();
        if (customSlug is not null && (!CatalogConsoleValidation.IsSlug(customSlug) || customSlug.Length > 300))
            errors["slug"] = ["Адреса має бути не довшою за 300 символів і містити лише латинські літери, цифри й дефіси."];

        var brand = await CatalogConsoleValidation.ResolveBrandAsync(db, input.Brand, null, errors, ct);
        var labelIds = input.LabelIds is null
            ? new List<Guid>()
            : await CatalogConsoleValidation.ResolveManualLabelsAsync(db, input.LabelIds, "labelIds", errors, ct);
        var description = sanitizer.Sanitize(input.DescriptionHtml);
        CatalogConsoleValidation.CheckLength(errors, "descriptionHtml", description, 20_000);

        var rawAttributes = (input.Attributes ?? []).ToList();
        var barcode = CatalogConsoleValidation.NullIfEmpty(input.Barcode);
        if (barcode is not null && !rawAttributes.Any(a => BarcodeAttributeNames.Contains(a.Name?.Trim() ?? string.Empty)))
        {
            rawAttributes.Insert(0, new ProductAttributeDto("Штрихкод", barcode));
        }

        var attributes = CatalogConsoleValidation.ValidateAttributes(rawAttributes, errors);

        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Use the same lock order as catalog imports. Allocate only after all validation succeeds.
        await ProductImportExclusions.LockAsync(db, ct);
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE catalog.products IN SHARE ROW EXCLUSIVE MODE", ct);
        var key = sku!.ToLowerInvariant();
        if (await db.Set<Product>().AnyAsync(p => p.Sku.ToLower() == key, ct))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["sku"] = ["Цей артикул уже є в каталозі або архіві."] });

        var now = time.GetUtcNow();
        var id = Guid.CreateVersion7(now);
        var displayName = CatalogConsoleValidation.NullIfEmpty(input.DisplayName);
        string slug;
        if (customSlug is not null)
        {
            if (await db.Set<Product>().AnyAsync(p => p.Slug == customSlug, ct))
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["slug"] = ["Така адреса вже зайнята іншим товаром."] });
            slug = customSlug;
        }
        else
        {
            var slugBase = Transliteration.ToSlug(displayName ?? name!);
            slugBase = slugBase.Length > 240 ? slugBase[..240].TrimEnd('-') : slugBase;
            slug = slugBase.Length > 0 ? slugBase : "product";
            if (await db.Set<Product>().AnyAsync(p => p.Slug == slug, ct)) slug = $"{slug}-{id:N}";
        }

        var isVisible = input.IsVisible == true;
        var defaultWarehouse = await CatalogWarehouseSource.ReadDefaultWarehouseAsync(db, ct);
        var internalCode = await NextProductCodeAsync(db, settings, user.StaffName(), ct);
        var product = new Product
        {
            Id = id,
            Name = name!,
            DisplayName = displayName,
            NavkoloId = $"local:{id:N}",
            SourceCode = internalCode,
            Sku = sku!,
            Slug = slug,
            CategoryId = input.CategoryId,
            Brand = brand,
            DescriptionHtml = description,
            VariantGroup = CatalogConsoleValidation.NullIfEmpty(input.VariantGroup),
            VariantLabel = CatalogConsoleValidation.NullIfEmpty(input.VariantLabel),
            SeoTitle = CatalogConsoleValidation.NullIfEmpty(input.SeoTitle),
            SeoDescription = CatalogConsoleValidation.NullIfEmpty(input.SeoDescription),
            CreatedAt = now,
            UpdatedAt = now,
            IsVisible = isVisible,
            DeliveryRestriction = input.DeliveryRestriction ?? DeliveryRestrictions.Standard,
            Price = new ProductPrice
            {
                ProductId = id,
                Amount = price,
                OldAmount = oldPrice,
                UpdatedAt = now,
            },
            Stock = new ProductStock
            {
                ProductId = id,
                AvailabilityMode = normalizedMode,
                UpdatedAt = now,
            },
            Attributes = attributes
                .Select((a, i) => new ProductAttribute
                {
                    Id = Guid.CreateVersion7(now),
                    ProductId = id,
                    Name = a.Name,
                    Value = a.Value,
                    SortOrder = i,
                })
                .ToList(),
        };
        SetProductEdited.MarkEdited(product, user, now);
        db.Add(product);
        if (attributes.Count > 0)
        {
            await CatalogDictionarySync.AddMissingAttributesAsync(db, attributes.Select(a => a.Name).ToList(), ct);
        }

        await db.SaveChangesAsync(ct);

        if (labelIds.Count > 0)
        {
            await ProductLabelLinks.ReplaceAsync(db, id, labelIds, ct);
            await db.SaveChangesAsync(ct);
        }

        if (defaultWarehouse is { } dw)
        {
            // catalog.product_stock has a composite FK to accounting.warehouse_stock(org_id, store_id, product_id).
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.warehouse_stock(org_id, store_id, product_id, quantity)
                VALUES ({dw.OrgId}, {dw.StoreId}, {id}, 0)
                ON CONFLICT DO NOTHING
                """, ct);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE catalog.product_stock
                SET warehouse_org_id = {dw.OrgId}, warehouse_store_id = {dw.StoreId}, updated_at = {now}
                WHERE product_id = {id}
                """, ct);
        }

        audit.Record("catalog.product_created", "Product", sku, new
        {
            id,
            internalCode,
            name,
            displayName,
            input.CategoryId,
            brand,
            price,
            oldPrice,
            isVisible,
            availabilityMode = normalizedMode,
            attributes = attributes.Count,
            labelIds,
            warehouseOrgId = defaultWarehouse?.OrgId,
            warehouseStoreId = defaultWarehouse?.StoreId,
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        if (isVisible)
        {
            await storefront.InvalidateAsync([.. ConsoleProductQueries.ProductTags, StorefrontTags.Catalog], ct);
        }

        return TypedResults.Created($"/api/v1/console/catalog/products/{id}", id);
    }

    // Called inside the creation transaction with catalog writes serialized. Keep the last
    // allocation even if the newest local product is permanently removed. A later import can
    // advance the counter. Only internal codes participate, never articles, barcodes or UUIDs.
    internal static async Task<string> NextProductCodeAsync(
        PoliValkoDbContext db, ISettingsStore settings, string actor, CancellationToken ct)
    {
        const string key = "catalog.last-product-code.v1";
        var previous = await settings.GetAsync<string>(key, ct, useCache: false) ?? "0";
        var next = await db.Database.SqlQuery<string>($"""
            WITH codes AS (
                SELECT btrim(CASE WHEN navkolo_id ILIKE 'dntrade-code:%'
                    THEN substr(navkolo_id, 14) ELSE source_code END) AS code
                FROM catalog.products
                UNION ALL
                SELECT btrim(substr(navkolo_id, 14)) FROM catalog.deleted_products
                WHERE navkolo_id ILIKE 'dntrade-code:%'
            )
            SELECT (greatest(max(code::numeric), {previous}::numeric) + 1)::text AS "Value"
            FROM codes WHERE code ~ '^[0-9]+$'
            """).SingleAsync(ct);
        await settings.SaveAsync(key, next, actor, ct);
        return next;
    }

    public static async Task<Results<NoContent, ProblemHttpResult>> SetArchiveAsync(Guid id, SetProductArchiveRequest input,
        PoliValkoDbContext db, ICatalogReservations reservations, IAuditLog audit, IStorefrontCache storefront, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ProductImportExclusions.LockAsync(db, ct);
        if (input.Archived)
        {
            await reservations.LockAsync([id], ct);
        }

        var product = await db.Set<Product>().FromSql($"SELECT * FROM catalog.products WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (product is null) return ConsoleProductQueries.ProductNotFound();
        if (!input.Archived && await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM catalog.product_merges WHERE duplicate_id = {id}
            """).AnyAsync(ct))
            return Problems.Create(409, "catalog.product_merged", "Товар об’єднано",
                "Дублікат пов’язаний з основною карткою. Знайдіть її за старим кодом у каталозі.");
        if (product.IsArchived != input.Archived)
        {
            if (input.Archived)
            {
                var reserved = await db.Set<ProductStock>().AsNoTracking()
                    .Where(s => s.ProductId == id)
                    .Select(s => s.ReservedQuantity)
                    .SingleOrDefaultAsync(ct);
                var hasOpenShortage = await db.Set<StockReservation>().AsNoTracking()
                    .AnyAsync(r => r.ProductId == id && !r.Released && !r.Consumed && r.ShortageQuantity > 0, ct);
                if (reserved > 0m || hasOpenShortage)
                {
                    return Problems.Create(
                        StatusCodes.Status409Conflict,
                        "catalog.product_archive_blocked",
                        "Не можна архівувати товар",
                        "Товар має активні резерви або дозакупівлю в замовленнях. Завершіть або скасуйте їх перед архівуванням.");
                }

                var warehouseQuantity = await db.Database.SqlQuery<decimal>($"""
                    SELECT COALESCE(SUM(quantity), 0) AS "Value"
                    FROM accounting.warehouse_stock
                    WHERE product_id = {id}
                    """).SingleAsync(ct);
                if (warehouseQuantity > 0m)
                {
                    return Problems.Create(
                        StatusCodes.Status409Conflict,
                        "catalog.product_archive_blocked",
                        "Не можна архівувати товар",
                        "На складах обліковується додатний залишок цього товару. Спишіть залишки перед архівуванням.");
                }
            }

            product.IsArchived = input.Archived;
            product.IsVisible = false;
            product.UpdatedAt = now;
            audit.Record(input.Archived ? "catalog.product_archived" : "catalog.product_restored", "Product", product.Sku, new { id });
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        await storefront.InvalidateAsync(ConsoleProductQueries.ProductTags, ct);
        return TypedResults.NoContent();
    }
}
