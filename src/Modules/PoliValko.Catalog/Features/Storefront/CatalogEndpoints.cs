using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace PoliValko.Catalog.Features.Storefront;

internal static class CatalogEndpoints
{
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder api)
    {
        var group = api.MapGroup(string.Empty).WithTags("Catalog");
        group.MapGet("/catalog/storefront-mode", StorefrontMode.Read).WithName("GetStorefrontMode");

        group.MapGet("/categories", GetCategoryTree.HandleAsync)
            .WithName("GetCategoryTree")
            .WithSummary("Дерево видимих категорій");

        group.MapGet("/categories/search", SearchCategories.HandleAsync)
            .WithName("SearchCategories")
            .WithSummary("Алгоритмічний пошук видимих категорій та груп каталогу");

        group.MapGet("/categories/{slug}", GetCategory.HandleAsync)
            .WithName("GetCategory")
            .WithSummary("Категорія з хлібними крихтами та підкатегоріями")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/products", SearchProducts.HandleAsync)
            .WithName("SearchProducts")
            .WithSummary("Пошук, фільтри, сортування й пагінація товарів із фасетами")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/products/cart-suggestions/list", CartSuggestions.ListAsync).WithName("CartSuggestions");

        group.MapGet("/products/{slug}", GetProduct.HandleAsync)
            .WithName("GetProduct")
            .WithSummary("Картка товару")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/catalog/availability", GetAvailability.HandleAsync)
            .WithName("GetProductAvailability")
            .WithSummary("Наявність товарів зараз, повз кеш сторінок: ids — до 100 ідентифікаторів через кому");

        group.MapGet("/bestsellers", GetBestsellers.HandleAsync)
            .WithName("GetBestsellers")
            .WithSummary("Товари, які найчастіше замовляли за останні 90 днів (без скасованих), лише видимі й у наявності, крім тих, що правило сезону лишає для інших місяців");

        group.MapGet("/catalog/photo-credits", GetPhotoCredits.HandleAsync)
            .WithName("GetPhotoCredits")
            .WithSummary("Автори й ліцензії фото товарів з відкритих джерел");

        group.MapGet("/collections", GetCollections.HandleAsync)
            .WithName("GetCollections")
            .WithSummary("Редакційні колекції головної з видимими товарами в погодженому порядку");

        group.MapGet("/catalog/brands", BrandPages.ListAsync)
            .WithName("GetBrandPages")
            .WithSummary("Бренди з власною сторінкою: щонайменше 5 видимих товарів із фото");

        group.MapGet("/catalog/brands/{slug}", BrandPages.GetAsync)
            .WithName("GetBrandPage")
            .WithSummary("Сторінка бренду")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/catalog/sitemap", GetSitemap.HandleAsync)
            .WithName("GetSitemap")
            .WithSummary("Адреси видимих розділів і товарів для sitemap.xml");

        group.MapGet("/catalog/merchant-feed", GetMerchantFeed.HandleAsync)
            .WithName("GetMerchantFeed")
            .WithSummary("Товари з ціною і фото для товарного фіда сервісів покупок");

        group.MapGet("/redirects/resolve", ResolveRedirect.HandleAsync)
            .WithName("ResolveRedirect")
            .WithSummary("Нова адреса для старого опублікованого шляху (постійне перенаправлення)")
            .ProducesProblem(StatusCodes.Status404NotFound);

        return api;
    }
}
