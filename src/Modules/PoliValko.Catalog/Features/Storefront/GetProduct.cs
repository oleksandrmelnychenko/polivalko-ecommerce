using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Pricing;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Web;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Storefront;

internal static class GetProduct
{
    public static async Task<Results<Ok<ProductDetailsDto>, ProblemHttpResult>> HandleAsync(
        string slug,
        PoliValkoDbContext db,
        ISettingsStore settings,
        TimeProvider time,
        CancellationToken ct)
    {
        var normalizedSlug = slug.Trim().ToLowerInvariant();
        var visibleProducts = await CatalogVisibility.ProductsAsync(db, ct);
        var row = await visibleProducts
            .AsNoTracking()
            .AsSplitQuery()
            .Where(p => p.Slug == normalizedSlug && p.IsVisible)
            .Join(db.Set<Category>(), p => p.CategoryId, c => c.Id, (p, c) => new
            {
                p.Id,
                p.Slug,
                p.IsBundle,
                p.Sku,
                p.NavkoloId,
                p.SourceCode,
                Name = p.DisplayName != null && p.DisplayName.Trim() != "" ? p.DisplayName : p.Name,
                p.Brand,
                p.DescriptionHtml,
                p.Price.Amount,
                OldAmount = p.Price.SaleUntil < StorefrontProduct.Today ? null : p.Price.OldAmount,
                Quantity = ((p.IsBundle ? StorefrontProduct.BundleStock(p.Id) : p.Stock.Quantity - p.Stock.ReservedQuantity)),
                AvailabilityMode = p.IsBundle && p.Stock.AvailabilityMode != ProductAvailabilityModes.ForceOutOfStock
                    ? ProductAvailabilityModes.WarehouseOnly : p.Stock.AvailabilityMode,
                p.IsVisible,
                p.VariantGroup,
                p.SeoTitle,
                p.SeoDescription,
                p.CreatedAt,
                Category = new CategoryRefDto(c.Id, c.Slug, c.Name),
                Images = p.Images.OrderBy(i => i.SortOrder).Select(i => new ProductImageDto(i.Url, i.Alt)).ToList(),
                Attributes = p.Attributes.OrderBy(a => a.SortOrder).ThenBy(a => a.Id).Select(a => new ProductAttributeDto(a.Name, a.Value)).ToList(),
            })
            .FirstOrDefaultAsync(ct);

        if (row is null)
        {
            return Problems.NotFound("catalog.product_not_found", "Товар не знайдено", $"Товару '{slug}' немає або він прихований.");
        }

        var variantRows = row.VariantGroup is null
            ? []
            : await visibleProducts
                .AsNoTracking()
                .Where(p => p.VariantGroup == row.VariantGroup && p.IsVisible && p.VariantLabel != null)
                .Select(p => new
                {
                    p.Id,
                    p.Slug,
                    Label = p.VariantLabel!,
                    Quantity = ((p.IsBundle ? StorefrontProduct.BundleStock(p.Id) : p.Stock.Quantity - p.Stock.ReservedQuantity)),
                    AvailabilityMode = p.IsBundle && p.Stock.AvailabilityMode != ProductAvailabilityModes.ForceOutOfStock
                    ? ProductAvailabilityModes.WarehouseOnly : p.Stock.AvailabilityMode,
                    p.IsVisible,
                    p.Price.Amount,
                })
                .ToListAsync(ct);

        var now = time.GetUtcNow();
        var supplierSettings = await SupplierAvailability.LoadSettingsAsync(settings, ct);
        var checkIds = variantRows
            .Where(v => SupplierAvailability.NeedsStorefrontSupplierSummary(v.Amount, v.IsVisible, v.Quantity, v.AvailabilityMode))
            .Select(v => v.Id);
        if (SupplierAvailability.NeedsStorefrontSupplierSummary(row.Amount, row.IsVisible, row.Quantity, row.AvailabilityMode))
        {
            checkIds = checkIds.Append(row.Id);
        }
        var summaries = await SupplierAvailability.LoadProductSummariesAsync(db, checkIds.Distinct().ToArray(), supplierSettings, now, ct);

        summaries.TryGetValue(row.Id, out var rowSummary);
        var mainAvailability = SupplierAvailability.Evaluate(
            row.Amount,
            row.IsVisible,
            row.Quantity,
            row.AvailabilityMode,
            supplierSettings,
            rowSummary);

        var variants = variantRows
            .OrderBy(v => v.Label, CategoryQueries.NaturalOrder)
            .ThenBy(v => v.Id)
            .Select(v =>
            {
                summaries.TryGetValue(v.Id, out var variantSummary);
                var variantAvailability = SupplierAvailability.Evaluate(
                    v.Amount,
                    v.IsVisible,
                    v.Quantity,
                    v.AvailabilityMode,
                    supplierSettings,
                    variantSummary);
                return new ProductVariantDto(
                    v.Slug,
                    v.Label,
                    variantAvailability.InStock,
                    v.Id == row.Id,
                    v.Id,
                    variantAvailability.DeliveryNote);
            })
            .ToList();

        var labels = await ProductLabelSet.LoadAsync(db, [row.Id], now, ct);
        var templates = await SeoTemplates.LoadAsync(settings, ct);
        var (seoTitle, seoDescription) = SeoTemplates.Fill(
            templates.Product,
            row.SeoTitle,
            // The product's own text says more in search results than the shop-wide template, when there is enough of it.
            string.IsNullOrWhiteSpace(row.SeoDescription) ? SeoTemplates.DescriptionSnippet(row.DescriptionHtml) : row.SeoDescription,
            new SeoTemplates.Values(row.Name, SeoTemplates.Price(row.Amount), row.Category.Name, row.Brand));

        var codes = ProductIdentifiers.Resolve(row.Id, row.NavkoloId, row.SourceCode, row.Sku,
            row.Attributes.FirstOrDefault(a => a.Name.Trim().Equals("Артикул DNTrade", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(a.Value))?.Value);
        List<BundlePartDto>? bundle = null;
        MoneyDto? savings = null;
        if (row.IsBundle)
        {
            var parts = await BundleParts.LoadAsync(db, [row.Id], ct);
            var ids = parts.Select(x => x.PartId).ToArray();
            var goods = await visibleProducts.Where(p => ids.Contains(p.Id) && p.IsVisible)
                .Select(p => new { p.Id, Name = p.DisplayName ?? p.Name, p.Price.Amount }).ToDictionaryAsync(p => p.Id, ct);
            if (goods.Count == parts.Count)
            {
                bundle = parts.Select(x => new BundlePartDto(goods[x.PartId].Name, x.Units)).ToList();
                var difference = parts.Sum(x => goods[x.PartId].Amount * x.Units) - row.Amount;
                if (difference > 0) savings = MoneyDto.Hryvnia(difference);
            }
            else mainAvailability = mainAvailability with { InStock = false };
        }
        var links = (await ProductLinks.LoadAsync(db, [row.Id], ct)).GetValueOrDefault(row.Id, ProductLinks.Empty);
        var linked = await CartSuggestions.AvailableAsync(db, visibleProducts, [.. links.Complements, .. links.Alternatives], time, ct);
        List<ProductListItemDto>? Selected(Guid[] ids) =>
            ids.Length == 0 ? null : linked.Where(p => ids.Contains(p.Id)).ToList();
        return TypedResults.Ok(new ProductDetailsDto(
            row.Id,
            row.Slug,
            codes.Article ?? string.Empty,
            row.Name,
            row.Brand,
            row.DescriptionHtml,
            MoneyDto.Hryvnia(row.Amount),
            ProductListing.OldPrice(row.Amount, row.OldAmount),
            mainAvailability.InStock,
            row.Category,
            row.Images,
            row.Attributes.Where(a => a.Name.Trim().ToLowerInvariant() is not
                ("код товару" or "внутрішній код" or "код dntrade" or "артикул dntrade")).ToList(),
            variants.Count > 1 ? variants : [],
            seoTitle,
            seoDescription,
            ProductListing.Badges(labels.For(row.Id, row.Amount, row.OldAmount, row.CreatedAt)),
            await BrandPages.SlugForAsync(db, visibleProducts, row.Brand, ct),
            mainAvailability.DeliveryNote, codes.Code, codes.Article, GetSitemap.HasLongDescription(row.DescriptionHtml),
            StorefrontProduct.ByMetre(row.Attributes.FirstOrDefault(a => a.Name.Trim().ToLowerInvariant() is
                "одиниця виміру" or "од. виміру" or "unit")?.Value), bundle, savings,
            Selected(links.Complements), Selected(links.Alternatives)));
    }
}
