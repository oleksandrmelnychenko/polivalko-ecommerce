using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Features.Storefront;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog.Features.Console.Products;

internal sealed record OrganicCategoryDto(Guid Id, string Slug, string Name, string? SeoTitle);
internal sealed record OrganicProductDto(Guid Id, string Slug, string Name, string Sku, string Category,
    string? Brand, string? SeoTitle, bool Photo, bool Attributes, bool Description);
internal sealed record OrganicCatalogDto(JsonElement Plan, List<OrganicCategoryDto> Categories, List<OrganicProductDto> Products);

internal static class OrganicCatalog
{
    private static readonly Lazy<JsonElement> Plan = new(() =>
    {
        using var stream = typeof(OrganicCatalog).Assembly.GetManifestResourceStream("OrganicPlan.json")
            ?? throw new InvalidOperationException("Missing organic search plan");
        return JsonSerializer.Deserialize<JsonElement>(stream);
    });

    public static async Task<Ok<OrganicCatalogDto>> HandleAsync(PoliValkoDbContext db, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var categories = await CategoryQueries.LoadVisibleCategoriesAsync(db, ct);
        var slugs = categories.ToDictionary(c => c.Id, c => c.Slug);
        // Include photo gaps even though GetSitemap excludes those products.
        var rows = await CatalogVisibility.Products(db, slugs.Keys.ToArray()).AsNoTracking()
            .Where(p => p.IsVisible)
            .OrderBy(p => p.Slug)
            .Select(p => new
            {
                p.Id, p.Slug, Name = p.DisplayName ?? p.Name, p.Sku, p.CategoryId, p.Brand, p.SeoTitle,
                Photo = p.Images.Any(),
                Attributes = p.Attributes.Any(a => a.Name.Trim() != "" && a.Value.Trim() != ""),
                Description = p.DescriptionHtml != null && p.DescriptionHtml.Trim() != "",
            }).ToListAsync(ct);
        return TypedResults.Ok(new OrganicCatalogDto(Plan.Value,
            categories.Select(c => new OrganicCategoryDto(c.Id, c.Slug, c.Name, c.SeoTitle)).ToList(),
            rows.Select(p => new OrganicProductDto(p.Id, p.Slug, p.Name, p.Sku, slugs[p.CategoryId],
                p.Brand, p.SeoTitle, p.Photo, p.Attributes, p.Description)).ToList()));
    }
}
