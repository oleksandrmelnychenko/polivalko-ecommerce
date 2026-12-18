using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;

namespace PoliValko.Catalog.Features.Console.Products;

internal static class StorefrontChanges
{
    public static UpdateProductRequest? Merge(UpdateProductRequest edit, ProductStorefrontSnapshot expected, Product product, IReadOnlyList<Guid> labels)
    {
        var conflict = false;
        T MergeField<T>(T original, T requested, T current, Func<T, T, bool>? equal = null)
        {
            equal ??= EqualityComparer<T>.Default.Equals;
            if (equal(original, requested)) return current;
            if (!equal(original, current) && !equal(requested, current)) conflict = true;
            return requested;
        }

        var attributes = product.Attributes.OrderBy(a => a.SortOrder).Select(a => new ProductAttributeDto(a.Name, a.Value)).ToList();
        var merged = edit with
        {
            DisplayName = MergeField(expected.DisplayName, edit.DisplayName, product.DisplayName),
            Slug = MergeField(expected.Slug, edit.Slug ?? expected.Slug, product.Slug),
            CategoryId = MergeField(expected.CategoryId, edit.CategoryId ?? expected.CategoryId, product.CategoryId),
            Brand = MergeField(expected.Brand, edit.Brand, product.Brand),
            DescriptionHtml = MergeField(expected.DescriptionHtml, edit.DescriptionHtml, product.DescriptionHtml),
            IsVisible = MergeField(expected.IsVisible, edit.IsVisible, product.IsVisible),
            SeoTitle = MergeField(expected.SeoTitle, edit.SeoTitle, product.SeoTitle),
            SeoDescription = MergeField(expected.SeoDescription, edit.SeoDescription, product.SeoDescription),
            Attributes = MergeField<IReadOnlyList<ProductAttributeDto>>(expected.Attributes, edit.Attributes ?? [], attributes, (a, b) => a.SequenceEqual(b)),
            LabelIds = edit.LabelIds is null ? null : MergeField(expected.LabelIds, edit.LabelIds, labels, (a, b) => a.ToHashSet().SetEquals(b)),
            DeliveryRestriction = expected.DeliveryRestriction is null
                ? edit.DeliveryRestriction
                : MergeField(expected.DeliveryRestriction, edit.DeliveryRestriction ?? expected.DeliveryRestriction, product.DeliveryRestriction),
            AvailabilityMode = expected.AvailabilityMode is null
                ? edit.AvailabilityMode
                : MergeField(expected.AvailabilityMode, edit.AvailabilityMode ?? expected.AvailabilityMode, product.Stock.AvailabilityMode),
        };
        return conflict ? null : merged;
    }
}
