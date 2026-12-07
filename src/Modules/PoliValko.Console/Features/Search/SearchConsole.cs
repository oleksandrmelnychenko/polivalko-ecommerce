using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.Ordering.Contracts;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Search;

internal static class SearchConsole
{
    private const int MinLength = 2;
    private const int Limit = 5;

    private static readonly SearchQueryOptions AccountingSearchOptions = new(
        MaxTokens: 6,
        EnableSynonyms: false,
        EnableTransliteration: true,
        EnableKeyboardLayout: true,
        EnableBarcodeParsing: false,
        AllowSingleLetterFallback: false);

    public static async Task<Ok<ConsoleSearchDto>> HandleAsync(
        string? q,
        ClaimsPrincipal user,
        HttpContext http,
        [FromServices] IStaffAccessResolver access,
        [FromServices] IOrderReporting orders,
        [FromServices] ICatalogReporting catalog,
        [FromServices] PoliValkoDbContext db,
        CancellationToken ct)
    {
        var term = q?.Trim() ?? string.Empty;
        if (term.Length < MinLength)
        {
            return TypedResults.Ok(new ConsoleSearchDto([], [], [], [], [], []));
        }

        var mine = await access.GetStaffAccessAsync(user, http.Items, ct);
        var orderHits = mine?.Has(PermissionKeys.OrdersView) == true
            ? await orders.SearchOrdersAsync(term, Limit, ct)
            : [];
        var products = mine?.Has(PermissionKeys.ProductsView) == true
            ? await catalog.SearchProductsAsync(term, Limit, ct)
            : [];
        var customers = mine?.Has(PermissionKeys.CustomersView) == true
            ? await orders.SearchCustomersAsync(term, Limit, ct)
            : [];
        var categories = mine?.Has(PermissionKeys.ProductsView) == true || mine?.Has(PermissionKeys.CategoriesManage) == true
            ? await catalog.SearchCategoriesAsync(term, Limit, ct)
            : [];
        var partners = mine?.Has(PermissionKeys.AccountingView) == true
            ? await SearchPartnersAsync(db, term, Limit, ct)
            : [];
        var documents = mine?.Has(PermissionKeys.AccountingView) == true
            ? await SearchDocumentsAsync(db, term, Limit, ct)
            : [];

        return TypedResults.Ok(new ConsoleSearchDto(
            orderHits.Select(o => new SearchOrderHitDto(o.Number, o.CustomerName, o.CustomerPhone, o.Status, MoneyDto.Hryvnia(o.Total), o.CreatedAt)).ToList(),
            products.Select(p => new SearchProductHitDto(p.Id, p.Name, p.Sku, p.ImageUrl, MoneyDto.Hryvnia(p.Price), p.IsVisible)).ToList(),
            customers.Select(c => new SearchCustomerHitDto(c.Phone, c.Name, c.Orders)).ToList(),
            categories.Select(c => new SearchCategoryHitDto(c.Id, c.Slug, c.Name, c.Path, c.ParentName, c.ProductCount, c.IsVisible)).ToList(),
            partners,
            documents));
    }

    private static async Task<IReadOnlyList<SearchPartnerHitDto>> SearchPartnersAsync(
        PoliValkoDbContext db,
        string term,
        int limit,
        CancellationToken ct)
    {
        var sqlTerms = SqlSearch.Build(term, AccountingSearchOptions);
        var required = sqlTerms.RequiredStems.Length > 0 ? sqlTerms.RequiredStems : [SearchTextNormalizer.Normalize(term)];
        var alt = sqlTerms.AltStems;
        var translit = sqlTerms.TranslitStems;
        var homoglyph = sqlTerms.HomoglyphStems;
        var normLower = sqlTerms.CleanedLower.Length > 0 ? sqlTerms.CleanedLower : term.ToLowerInvariant();
        var normFrom = SqlSearch.NormalizeFrom;
        var normTo = SqlSearch.NormalizeTo;
        var homoFrom = SqlSearch.HomoglyphFrom;
        var homoTo = SqlSearch.HomoglyphTo;

        return await db.Database.SqlQuery<SearchPartnerHitDto>($"""
            WITH prepared AS (
                SELECT
                    p.id,
                    p.title,
                    p.details->'category'->>'title' AS category,
                    p.note,
                    p.source_id,
                    translate(lower(coalesce(p.title, '')), {normFrom}, {normTo}) AS norm_title,
                    translate(
                        lower(
                            coalesce(p.title, '') || ' ' ||
                            coalesce(p.source_title, '') || ' ' ||
                            coalesce(p.source_id, '') || ' ' ||
                            coalesce(p.note, '') || ' ' ||
                            coalesce(p.details->'category'->>'title', '') || ' ' ||
                            coalesce((
                                SELECT string_agg(coalesce(a.title, '') || ' ' || coalesce(a.source_title, ''), ' ')
                                FROM accounting.partners a
                                WHERE a.merged_into = p.id
                            ), '')
                        ),
                        {normFrom},
                        {normTo}
                    ) AS hay
                FROM accounting.partners p
                WHERE p.merged_into IS NULL
            )
            SELECT pr.id, pr.title, pr.category, pr.note, pr.source_id
            FROM prepared pr
            WHERE (
                NOT EXISTS (SELECT 1 FROM unnest({required}) AS tok WHERE strpos(pr.hay, tok) = 0)
                OR (cardinality({alt}) > 0 AND NOT EXISTS (SELECT 1 FROM unnest({alt}) AS tok WHERE strpos(pr.hay, tok) = 0))
                OR (cardinality({translit}) > 0 AND NOT EXISTS (SELECT 1 FROM unnest({translit}) AS tok WHERE strpos(pr.hay, tok) = 0))
                OR (cardinality({homoglyph}) > 0 AND NOT EXISTS (
                    SELECT 1 FROM unnest({homoglyph}) AS tok
                    WHERE strpos(translate(pr.hay, {homoFrom}, {homoTo}), tok) = 0
                ))
            )
            ORDER BY
                CASE
                    WHEN pr.norm_title = {normLower} THEN 0
                    WHEN strpos(pr.norm_title, {normLower}) = 1 THEN 1
                    WHEN strpos(pr.norm_title, {normLower}) > 0 THEN 2
                    ELSE 3
                END,
                lower(pr.title) ASC,
                pr.id ASC
            LIMIT {limit}
            """).ToListAsync(ct);
    }

    private static async Task<IReadOnlyList<SearchDocumentHitDto>> SearchDocumentsAsync(
        PoliValkoDbContext db,
        string term,
        int limit,
        CancellationToken ct)
    {
        var sqlTerms = SqlSearch.Build(term, AccountingSearchOptions);
        var required = sqlTerms.RequiredStems.Length > 0 ? sqlTerms.RequiredStems : [SearchTextNormalizer.Normalize(term)];
        var alt = sqlTerms.AltStems;
        var translit = sqlTerms.TranslitStems;
        var homoglyph = sqlTerms.HomoglyphStems;
        var normLower = sqlTerms.CleanedLower.Length > 0 ? sqlTerms.CleanedLower : term.ToLowerInvariant();
        var normFrom = SqlSearch.NormalizeFrom;
        var normTo = SqlSearch.NormalizeTo;
        var homoFrom = SqlSearch.HomoglyphFrom;
        var homoTo = SqlSearch.HomoglyphTo;

        return await db.Database.SqlQuery<SearchDocumentHitDto>($"""
            WITH prepared AS (
                SELECT
                    d.id,
                    d.entity_type,
                    d.kind,
                    d.number,
                    d.day,
                    d.partner_title,
                    d.amount AS total,
                    d.status,
                    translate(lower(coalesce(d.number, '')), {normFrom}, {normTo}) AS norm_number,
                    translate(
                        lower(
                            coalesce(d.number, '') || ' ' ||
                            coalesce(d.source_id, '') || ' ' ||
                            coalesce(d.partner_title, '') || ' ' ||
                            coalesce(d.organization, '') || ' ' ||
                            coalesce(d.agreement, '')
                        ),
                        {normFrom},
                        {normTo}
                    ) AS hay
                FROM accounting.document_register d
            )
            SELECT pr.id, pr.entity_type, pr.kind, pr.number, pr.day, pr.partner_title, pr.total, pr.status
            FROM prepared pr
            WHERE (
                NOT EXISTS (SELECT 1 FROM unnest({required}) AS tok WHERE strpos(pr.hay, tok) = 0)
                OR (cardinality({alt}) > 0 AND NOT EXISTS (SELECT 1 FROM unnest({alt}) AS tok WHERE strpos(pr.hay, tok) = 0))
                OR (cardinality({translit}) > 0 AND NOT EXISTS (SELECT 1 FROM unnest({translit}) AS tok WHERE strpos(pr.hay, tok) = 0))
                OR (cardinality({homoglyph}) > 0 AND NOT EXISTS (
                    SELECT 1 FROM unnest({homoglyph}) AS tok
                    WHERE strpos(translate(pr.hay, {homoFrom}, {homoTo}), tok) = 0
                ))
            )
            ORDER BY
                CASE
                    WHEN pr.norm_number = {normLower} THEN 0
                    WHEN strpos(pr.norm_number, {normLower}) = 1 THEN 1
                    WHEN strpos(pr.norm_number, {normLower}) > 0 THEN 2
                    ELSE 3
                END,
                pr.day DESC NULLS LAST,
                pr.id DESC
            LIMIT {limit}
            """).ToListAsync(ct);
    }
}
