using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Console.Redirects;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Infrastructure.Text;

namespace PoliValko.Catalog.Features.Console.Products;

internal static class UpdateProduct
{
    public static async Task<Results<Ok<ConsoleProductDto>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        Guid id,
        UpdateProductRequest request,
        ClaimsPrincipal user,
        PoliValkoDbContext db,
        ICatalogReservations reservations,
        IOutbox outbox,
        IRichTextSanitizer sanitizer,
        IAuditLog audit,
        IStorefrontCache storefront,
        TimeProvider time,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (request.AvailabilityMode is not null || request.DeliveryRestriction is not null)
        {
            await reservations.LockAsync([id], ct);
        }
        if (request.Accounting is not null)
        {
            // Share the manual create path's lock so two edits cannot claim the same SKU.
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE catalog.products IN SHARE ROW EXCLUSIVE MODE", ct);
        }
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM catalog.products WHERE id = {id} FOR UPDATE", ct);
        var product = await ConsoleProductQueries.LoadProductAsync(db, id, tracking: true, ct);
        if (product is null)
        {
            return ConsoleProductQueries.ProductNotFound();
        }

        if (product.IsArchived)
        {
            return TypedResults.Problem(statusCode: 409, detail: "Спершу відновіть товар з архіву.");
        }

        var errors = new Dictionary<string, string[]>();
        if (request.ExpectedStorefront is { } expected)
        {
            if (expected.Attributes is null || expected.LabelIds is null)
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["expectedStorefront"] = ["Вкажіть вихідні характеристики та мітки товару."] });

            var labels = await db.Set<ProductLabelLink>().Where(link => link.ProductId == id).Select(link => link.LabelId).ToListAsync(ct);
            var merged = StorefrontChanges.Merge(request, expected, product, labels);
            if (merged is null)
                return TypedResults.Problem(statusCode: 409, detail: "Інший працівник змінив ті самі поля товару. Оновіть картку та перевірте актуальні значення.");
            request = merged;
        }
        var original = new ProductAccountingFields(product.Sku, product.Name, product.NavkoloGroupRef, product.VariantGroup, product.VariantLabel);
        if (request.Accounting is { } edit)
        {
            if (edit.Value is null || edit.Expected is null)
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["accounting"] = ["Вкажіть вихідні й нові дані товару."] });
            if (original != edit.Expected)
                return TypedResults.Problem(statusCode: 409, detail: "Облікові дані змінилися. Відкрийте картку повторно й перевірте зміни.");
            var sku = edit.Value.Sku?.Trim();
            if (sku is not { Length: > 0 and <= 100 } || sku.Any(char.IsControl))
                errors["sku"] = ["Введіть артикул до 100 символів."];
            else if (sku != product.Sku && await db.Set<Product>().AnyAsync(p => p.Id != id && p.Sku.ToLower() == sku.ToLower(), ct))
                errors["sku"] = ["Цей артикул уже є в каталозі або архіві."];
            if (edit.Value.Name?.Trim() is not { Length: > 0 and <= 500 })
                errors["name"] = ["Введіть назву до 500 символів."];
            CatalogConsoleValidation.CheckLength(errors, "groupRef", edit.Value.GroupRef, 100);
            CatalogConsoleValidation.CheckLength(errors, "variantGroup", edit.Value.VariantGroup, 100);
            CatalogConsoleValidation.CheckLength(errors, "variantLabel", edit.Value.VariantLabel, 100);
        }
        var slug = string.IsNullOrWhiteSpace(request.Slug) ? product.Slug : request.Slug.Trim().ToLowerInvariant();
        if (!CatalogConsoleValidation.IsSlug(slug) || slug.Length > 300)
        {
            errors["slug"] = ["Адреса має бути не довшою за 300 символів і містити лише латинські літери, цифри й дефіси."];
        }
        else if (slug != product.Slug && await db.Set<Product>().AnyAsync(p => p.Slug == slug, ct))
        {
            errors["slug"] = ["Така адреса вже зайнята іншим товаром."];
        }

        var categoryId = request.CategoryId ?? product.CategoryId;
        if (!await db.Set<Category>().AnyAsync(c => c.Id == categoryId, ct))
        {
            errors["categoryId"] = ["Розділ не знайдено."];
        }

        CatalogConsoleValidation.CheckLength(errors, "displayName", request.DisplayName, 500);
        var brand = await CatalogConsoleValidation.ResolveBrandAsync(db, request.Brand, product.Brand, errors, ct);
        var labelIds = request.LabelIds is null ? null : await CatalogConsoleValidation.ResolveManualLabelsAsync(db, request.LabelIds, "labelIds", errors, ct);
        CatalogConsoleValidation.CheckLength(errors, "seoTitle", request.SeoTitle, 200);
        CatalogConsoleValidation.CheckLength(errors, "seoDescription", request.SeoDescription, 500);
        var description = sanitizer.Sanitize(request.DescriptionHtml);
        CatalogConsoleValidation.CheckLength(errors, "descriptionHtml", description, 20_000);
        var attributes = CatalogConsoleValidation.ValidateAttributes(request.Attributes, errors);
        if (request.DeliveryRestriction is { } restriction && !DeliveryRestrictions.IsValid(restriction))
            errors["deliveryRestriction"] = ["Оберіть доступний режим доставки."];
        var normalizedMode = request.AvailabilityMode?.Trim().ToLowerInvariant();
        if (normalizedMode is not null && !ProductAvailabilityModes.IsValid(normalizedMode))
        {
            errors["availabilityMode"] = [$"Допустимі режими: {string.Join(", ", ProductAvailabilityModes.All)}."];
        }

        if (request.ComplementIds is { } ids && !await ProductLinks.ValidTargetsAsync(db, ids, [id], ct))
            errors["complementIds"] = ["Оберіть до 10 різних товарів поза архівом. Поточний товар додати не можна."];
        if (request.AlternativeIds is { } alternatives && !await ProductLinks.ValidTargetsAsync(db, alternatives, [id], ct))
            errors["alternativeIds"] = ["Оберіть до 10 різних аналогів поза архівом. Поточний товар додати не можна."];

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var before = new { product.DisplayName, product.Slug, product.CategoryId, product.Brand, product.IsVisible, product.SeoTitle, product.SeoDescription, product.Stock.AvailabilityMode, product.DeliveryRestriction };
        var oldSlug = product.Slug;
        var now = time.GetUtcNow();
        if ((request.ComplementIds is not null || request.AlternativeIds is not null) &&
            !await ProductLinks.TrySetAsync(db, id, request, user.StaffName(), now, ct))
            return TypedResults.Problem(statusCode: 409, detail: "Зв’язки змінилися або товар одночасно вибрано як супутній та аналог. Оновіть картку й перевірте вибір.");
        var availabilityModeChanged = false;

        if (normalizedMode is not null && product.Stock.AvailabilityMode != normalizedMode)
        {
            product.Stock.AvailabilityMode = normalizedMode;
            product.Stock.UpdatedAt = now;
            availabilityModeChanged = true;
            outbox.Enqueue(new StockAvailabilityChanged { OrdersOnly = false });
        }

        if (request.Accounting?.Value is { } account)
        {
            product.Sku = account.Sku.Trim();
            product.Name = account.Name.Trim();
            product.NavkoloGroupRef = CatalogConsoleValidation.NullIfEmpty(account.GroupRef);
            product.VariantGroup = CatalogConsoleValidation.NullIfEmpty(account.VariantGroup);
            product.VariantLabel = CatalogConsoleValidation.NullIfEmpty(account.VariantLabel);
        }

        product.DisplayName = CatalogConsoleValidation.NullIfEmpty(request.DisplayName);
        product.Slug = slug;
        product.CategoryId = categoryId;
        product.Brand = brand;
        product.DescriptionHtml = description;
        product.IsVisible = request.IsVisible;
        if (request.DeliveryRestriction is not null) product.DeliveryRestriction = request.DeliveryRestriction;
        product.SeoTitle = CatalogConsoleValidation.NullIfEmpty(request.SeoTitle);
        product.SeoDescription = CatalogConsoleValidation.NullIfEmpty(request.SeoDescription);
        product.UpdatedAt = now;
        SetProductEdited.MarkEdited(product, user, now);

        db.RemoveRange(product.Attributes);
        product.Attributes = attributes
            .Select((a, i) => new ProductAttribute { Id = Guid.CreateVersion7(now), ProductId = product.Id, Name = a.Name, Value = a.Value, SortOrder = i })
            .ToList();

        await CatalogDictionarySync.AddMissingAttributesAsync(db, attributes.Select(a => a.Name).ToList(), ct);
        if (labelIds is not null)
        {
            await ProductLabelLinks.ReplaceAsync(db, product.Id, labelIds, ct);
        }

        if (oldSlug != slug)
        {
            await RedirectWriter.AddRedirectAsync(db, $"/product/{oldSlug}", $"/product/{slug}", now, ct);
        }

        audit.Record("catalog.product_updated", "Product", product.Sku, new
        {
            productId = product.Id,
            before,
            accounting = request.Accounting,
            after = new { product.DisplayName, product.Slug, product.CategoryId, product.Brand, product.IsVisible, product.SeoTitle, product.SeoDescription, product.Stock.AvailabilityMode, product.DeliveryRestriction },
            attributes = attributes.Count,
            labelIds,
            request.ComplementIds,
            request.AlternativeIds,
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var tags = new List<string>(ConsoleProductQueries.ProductTags);
        if (availabilityModeChanged) tags.Add(StorefrontTags.Catalog);
        if (oldSlug != slug) tags.Add(StorefrontTags.Redirects);
        await storefront.InvalidateAsync(tags, ct);

        return TypedResults.Ok(await ConsoleProductQueries.ToDtoAsync(db, product, time.GetUtcNow(), ct));
    }
}
