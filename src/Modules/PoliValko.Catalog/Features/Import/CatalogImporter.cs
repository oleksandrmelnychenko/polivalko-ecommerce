using Microsoft.EntityFrameworkCore;
using PoliValko.SharedKernel;
using Microsoft.Extensions.Options;
using PoliValko.Catalog.Configuration;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Infrastructure.Sync;
using PoliValko.Infrastructure.Text;

namespace PoliValko.Catalog.Features.Import;

internal sealed partial class CatalogImporter(
    PoliValkoDbContext db,
    IOptions<CatalogOptions> options,
    IRichTextSanitizer sanitizer,
    IStorefrontCache storefront,
    TimeProvider time,
    IAuditLog audit,
    ICatalogReservations reservations) : ICatalogImporter
{
    private const int BatchSize = 500;

    public async Task<CatalogImportResult> ImportProductsAsync(
        IReadOnlyList<NavkoloProductRecord> records, CancellationToken ct, bool disableMissing = false)
    {
        if (disableMissing && (records.Count == 0 || db.Database.CurrentTransaction is null))
            throw new InvalidOperationException("A full catalog sync requires a non-empty feed and an enclosing transaction.");
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var errors = new List<SyncError>();
        var exclusions = await ProductImportExclusions.LoadAsync(db, ct);
        var incoming = records.Where(r => !exclusions.Contains(r.NavkoloId, r.SourceCode, r.Sku)).ToArray();
        var valid = ImportValidation.Validate(incoming, errors);

        var ids = valid.Select(r => r.NavkoloId!).Distinct().ToList();
        var affectedProductIds = ids.Count == 0
            ? Array.Empty<Guid>()
            : await db.Set<Product>()
                .AsNoTracking()
                .Where(p => ids.Contains(p.NavkoloId))
                .Select(p => p.Id)
                .ToArrayAsync(ct);
        // Lock incoming and disappearing products together in the checkout lock order.
        // Only hide rows from this snapshot, never a product created during the import.
        var missingIds = disableMissing && errors.Count == 0
            ? await db.Set<Product>().Where(p => p.IsVisible && !p.NavkoloId.StartsWith("local:")
                && !p.NavkoloId.StartsWith("dntrade-code:") && !ids.Contains(p.NavkoloId))
                .Select(p => p.Id).ToArrayAsync(ct)
            : Array.Empty<Guid>();
        await reservations.LockAsync(missingIds.Length == 0 ? affectedProductIds : [.. affectedProductIds, .. missingIds], ct);

        var existing = affectedProductIds.Length == 0
            ? new Dictionary<string, Product>()
            : await db.Set<Product>()
                .Include(p => p.Price)
                .Include(p => p.Stock)
                .Include(p => p.Images)
                .Include(p => p.Attributes)
                .Where(p => affectedProductIds.Contains(p.Id))
                .AsSplitQuery()
                .ToDictionaryAsync(p => p.NavkoloId, ct);

        var skus = valid.Select(r => r.Sku!).Distinct().ToList();
        var skuOwners = skus.Count == 0
            ? []
            : await db.Set<Product>()
                .AsNoTracking()
                .Where(p => skus.Contains(p.Sku))
                .Select(p => new { p.Sku, p.NavkoloId })
                .ToListAsync(ct);
        var ownersBySku = skuOwners.ToLookup(o => o.Sku, o => o.NavkoloId, StringComparer.Ordinal);
        var categories = await db.Set<Category>().ToListAsync(ct);
        // Live API carries both category UUID and title; file imports keep the explicit mapping contract.
        foreach (var group in valid.Where(r => !string.IsNullOrWhiteSpace(r.GroupName)).GroupBy(r => r.GroupRef!))
        {
            if (categories.Any(c => c.NavkoloRef == group.Key)) continue;
            var name = group.First().GroupName!.Trim();
            var matching = categories.FirstOrDefault(c => string.Equals(c.NavkoloRef, name, StringComparison.OrdinalIgnoreCase));
            if (matching is not null) { matching.NavkoloRef = group.Key; continue; }
            var slug = Transliteration.ToSlug(name);
            if (string.IsNullOrWhiteSpace(slug)) slug = "navkolo";
            slug = slug[..Math.Min(slug.Length, 150)];
            if (categories.Any(c => c.Slug == slug)) slug += "-" + Guid.NewGuid().ToString("N")[..8];
            var category = new Category { Id = Guid.CreateVersion7(), Name = name[..Math.Min(name.Length, 200)], Slug = slug,
                NavkoloRef = group.Key, SortOrder = categories.Count,
                IsVisible = !options.Value.HiddenNavkoloGroups.Contains(name, StringComparer.OrdinalIgnoreCase) };
            categories.Add(category);
            db.Add(category);
        }
        var byGroup = categories.Where(c => c.NavkoloRef != null)
            .GroupBy(c => c.NavkoloRef!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.ParentId.HasValue).First(), StringComparer.OrdinalIgnoreCase);
        var slugs = (await db.Set<Product>().AsNoTracking().Select(p => p.Slug).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var hidden = options.Value.HiddenNavkoloGroups.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var now = time.GetUtcNow();
        int created = 0, updated = 0, unchanged = records.Count - incoming.Length, pending = 0;

        foreach (var record in valid)
        {
            var label = record.Sku!;
            if (ownersBySku[record.Sku!].FirstOrDefault(id => id != record.NavkoloId) is { } owner)
            {
                errors.Add(new SyncError(label, $"Артикул уже належить іншому товару Navkolo ({owner})."));
                continue;
            }

            var isHidden = hidden.Contains(record.GroupRef!) || (record.GroupName is { } groupName && hidden.Contains(groupName));
            if (!existing.TryGetValue(record.NavkoloId!, out var product))
            {
                if (!byGroup.TryGetValue(record.GroupRef!, out var category))
                {
                    errors.Add(new SyncError(label, $"Невідома група Navkolo «{record.GroupRef}». Зв'яжіть її з розділом сайту в консолі."));
                    continue;
                }

                product = Create(record, category.Id, ProductFieldWriter.UniqueSlug(record, slugs), !isHidden, now);
                db.Add(product);
                created++;
            }
            else if (ApplyNavkoloFields(product, record, isHidden, now))
            {
                updated++;
            }
            else
            {
                unchanged++;
                continue;
            }

            if (++pending >= BatchSize)
            {
                ProductFieldWriter.AuditPrices(db, audit, "catalog.price_imported");
                await db.SaveChangesAsync(ct);
                pending = 0;
            }
        }

        ProductFieldWriter.AuditPrices(db, audit, "catalog.price_imported");
        await db.SaveChangesAsync(ct);
        if (created + updated > 0)
        {
            await CatalogDictionarySync.SyncAttributesAsync(db, ct);
            await CatalogDictionarySync.SyncBrandsAsync(db, ct);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
            if (created + updated > 0)
            {
                await storefront.InvalidateAsync([StorefrontTags.Catalog, StorefrontTags.Products, StorefrontTags.Collections], ct);
            }
        }

        if (missingIds.Length > 0 && errors.Count == 0)
        {
            updated += await db.Set<Product>()
                .Where(p => missingIds.Contains(p.Id) && p.IsVisible && !p.NavkoloId.StartsWith("local:")
                    && !p.NavkoloId.StartsWith("dntrade-code:") && !ids.Contains(p.NavkoloId))
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsVisible, false), ct);
        }

        return new CatalogImportResult(created, updated, unchanged, errors);
    }

    public async Task<CatalogImportResult> ApplyPriceStockAsync(IReadOnlyList<PriceStockRecord> records, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var errors = new List<SyncError>();
        var exclusions = await ProductImportExclusions.LoadAsync(db, ct);
        var ids = records.Select(r => r.NavkoloId).Distinct().ToList();
        var affectedProductIds = ids.Count == 0
            ? Array.Empty<Guid>()
            : await db.Set<Product>()
                .AsNoTracking()
                .Where(p => ids.Contains(p.NavkoloId))
                .Select(p => p.Id)
                .ToArrayAsync(ct);
        await reservations.LockAsync(affectedProductIds, ct);
        var products = affectedProductIds.Length == 0
            ? new Dictionary<string, Product>()
            : await db.Set<Product>()
                .Include(p => p.Price)
                .Include(p => p.Stock)
                .Where(p => affectedProductIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.NavkoloId, ct);

        var now = time.GetUtcNow();
        int updated = 0, unchanged = 0;
        foreach (var record in records)
        {
            if (exclusions.Contains(record.NavkoloId))
            {
                unchanged++;
                continue;
            }
            if (record.Price < 0 || record.Stock < 0)
            {
                errors.Add(new SyncError(record.NavkoloId, "Від'ємна ціна або залишок."));
                continue;
            }

            if (!products.TryGetValue(record.NavkoloId, out var product))
            {
                errors.Add(new SyncError(record.NavkoloId, "Товар ще не імпортовано на сайт."));
                continue;
            }

            var changed = ProductFieldWriter.SetPrice(product, record.Price, record.OldPrice, now, skipWarehouseManaged: true) | ProductFieldWriter.SetStock(product, record.Stock, now);
            if (changed)
            {
                updated++;
            }
            else
            {
                unchanged++;
            }
        }

        ProductFieldWriter.AuditPrices(db, audit, "catalog.price_imported");
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
            if (updated > 0)
            {
                await storefront.InvalidateAsync([StorefrontTags.Products, StorefrontTags.Collections], ct);
            }
        }

        return new CatalogImportResult(0, updated, unchanged, errors);
    }

    private Product Create(NavkoloProductRecord record, Guid categoryId, string slug, bool visible, DateTimeOffset now)
    {
        var id = Guid.CreateVersion7(now);
        var product = new Product
        {
            Id = id,
            NavkoloId = record.NavkoloId!,
            SourceCode = record.SourceCode?.Trim(),
            Sku = record.Sku!,
            Name = record.Name!,
            NavkoloGroupRef = record.GroupRef,
            VariantGroup = ProductFieldWriter.Clip(record.VariantGroup, 100),
            VariantLabel = ProductFieldWriter.Clip(record.VariantLabel, 100),
            Slug = slug,
            CategoryId = categoryId,
            Brand = ProductFieldWriter.Clip(record.Brand, 200),
            DescriptionHtml = sanitizer.Sanitize(ImportText.TextToHtml(record.Description)),
            IsVisible = visible,
            CreatedAt = now,
            UpdatedAt = now,
            Price = new ProductPrice { ProductId = id, Amount = record.Price!.Value, OldAmount = record.OldPrice, UpdatedAt = now },
            Stock = new ProductStock { ProductId = id, Quantity = record.Stock ?? 0, UpdatedAt = now },
        };
        ProductFieldWriter.FillSiteFields(product, record, now);
        return product;
    }

    private bool ApplyNavkoloFields(Product product, NavkoloProductRecord record, bool hidden, DateTimeOffset now)
    {
        var changed = false;
        var hadCodeFallback = product.Sku == product.SourceCode;
        if (!string.IsNullOrWhiteSpace(record.SourceCode))
        {
            changed |= ProductFieldWriter.Set(product.SourceCode, record.SourceCode.Trim(), v => product.SourceCode = v);
        }
        // A missing supplier SKU is represented by the store code on insert only.
        if (record.Sku != record.SourceCode || hadCodeFallback)
        {
            changed |= ProductFieldWriter.Set(product.Sku, record.Sku!, v => product.Sku = v);
        }
        changed |= ProductFieldWriter.Set(product.Name, record.Name!, v => product.Name = v);
        changed |= ProductFieldWriter.Set(product.NavkoloGroupRef, record.GroupRef, v => product.NavkoloGroupRef = v);
        changed |= ProductFieldWriter.Set(product.VariantGroup, ProductFieldWriter.Clip(record.VariantGroup, 100), v => product.VariantGroup = v);
        changed |= ProductFieldWriter.Set(product.VariantLabel, ProductFieldWriter.Clip(record.VariantLabel, 100), v => product.VariantLabel = v);
        changed |= ProductFieldWriter.SetPrice(product, record.Price!.Value, record.OldPrice, now, skipWarehouseManaged: true);
        changed |= ProductFieldWriter.SetStock(product, record.Stock ?? 0, now);

        if (hidden && product.IsVisible)
        {
            product.IsVisible = false;
            changed = true;
        }

        if (product.Brand is null && ProductFieldWriter.Clip(record.Brand, 200) is { } brand)
        {
            product.Brand = brand;
            changed = true;
        }

        if (product.DescriptionHtml is null && sanitizer.Sanitize(ImportText.TextToHtml(record.Description)) is { } description)
        {
            product.DescriptionHtml = description;
            changed = true;
        }

        changed |= ProductFieldWriter.FillSiteFields(product, record, now);
        return changed;
    }
}
