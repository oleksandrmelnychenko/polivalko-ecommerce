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
        var canViewProducts = mine?.Has(PermissionKeys.ProductsView) == true;
        var catalogHits = canViewProducts || mine?.Has(PermissionKeys.CategoriesManage) == true
            ? await catalog.SearchCatalogAsync(term, canViewProducts, Limit, ct)
            : new CatalogSearchHits([], []);
        var customers = mine?.Has(PermissionKeys.CustomersView) == true
            ? await orders.SearchCustomersAsync(term, Limit, ct)
            : [];
        IReadOnlyList<SearchPartnerHitDto> partners = [];
        IReadOnlyList<SearchDocumentHitDto> documents = [];
        if (mine?.IsSuperuser == true)
        {
            var terms = SqlSearch.Build(term, AccountingSearchOptions);
            var words = SqlSearch.FuzzyNameWords(term);
            partners = await SearchPartnersAsync(db, term, terms, words, Limit, ct);
            documents = await SearchDocumentsAsync(db, term, terms, words, Limit, ct);
        }

        return TypedResults.Ok(new ConsoleSearchDto(
            orderHits.Select(o => new SearchOrderHitDto(o.Number, o.CustomerName, o.CustomerPhone, o.Status, MoneyDto.Hryvnia(o.Total), o.CreatedAt)).ToList(),
            catalogHits.Products.Select(p => new SearchProductHitDto(p.Id, p.Name, p.Sku, p.ImageUrl, MoneyDto.Hryvnia(p.Price), p.IsVisible)).ToList(),
            customers.Select(c => new SearchCustomerHitDto(c.Phone, c.Name, mine?.IsSuperuser == true ? c.Orders : null)).ToList(),
            catalogHits.Categories.Select(c => new SearchCategoryHitDto(c.Id, c.Slug, c.Name, c.Path, c.ParentName, c.ProductCount, c.IsVisible)).ToList(),
            partners,
            documents));
    }

    private static async Task<IReadOnlyList<SearchPartnerHitDto>> SearchPartnersAsync(
        PoliValkoDbContext db,
        string term,
        SqlSearch.SqlSearchTerms sqlTerms,
        string[] words,
        int limit,
        CancellationToken ct)
    {
        var anchor = words.FirstOrDefault() ?? string.Empty;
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
                            coalesce(aliases.names, '')
                        ),
                        {normFrom},
                        {normTo}
                    ) AS hay
                FROM accounting.partners p
                LEFT JOIN (
                    SELECT merged_into, string_agg(concat_ws(' ', title, source_title), ' ') AS names
                    FROM accounting.partners
                    WHERE merged_into IS NOT NULL
                    GROUP BY merged_into
                ) aliases ON aliases.merged_into = p.id
                WHERE p.merged_into IS NULL AND p.archived_at IS NULL
            ), direct_hits AS MATERIALIZED (
                SELECT pr.id, pr.title, pr.category, pr.note, pr.source_id,
                       CASE
                           WHEN pr.norm_title = {normLower} THEN 0
                           WHEN strpos(pr.norm_title, {normLower}) = 1 THEN 1
                           WHEN strpos(pr.norm_title, {normLower}) > 0 THEN 2
                           ELSE 3
                       END AS priority, 0::real AS similarity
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
                ORDER BY priority, lower(title), id
                LIMIT {limit}
            ), candidates AS (
                SELECT * FROM direct_hits
                UNION ALL
                SELECT p.id, p.title, p.details->'category'->>'title', p.note, p.source_id,
                       4, word_similarity({anchor}, p.title)
                FROM accounting.partners p
                WHERE {anchor} <> '' AND NOT EXISTS (SELECT 1 FROM direct_hits)
                  AND p.merged_into IS NULL AND p.archived_at IS NULL AND {anchor} <% p.title AND p.title %> ALL ({words})
            )
            SELECT id, title, category, note, source_id
            FROM candidates
            ORDER BY priority, similarity DESC, lower(title), id
            LIMIT {limit}
            """).ToListAsync(ct);
    }

    private static async Task<IReadOnlyList<SearchDocumentHitDto>> SearchDocumentsAsync(
        PoliValkoDbContext db,
        string term,
        SqlSearch.SqlSearchTerms sqlTerms,
        string[] words,
        int limit,
        CancellationToken ct)
    {
        var anchor = words.FirstOrDefault() ?? string.Empty;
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
            ), direct_hits AS MATERIALIZED (
                SELECT pr.id, pr.entity_type, pr.kind, pr.number, pr.day, pr.partner_title, pr.total, pr.status,
                       CASE
                           WHEN pr.norm_number = {normLower} THEN 0
                           WHEN strpos(pr.norm_number, {normLower}) = 1 THEN 1
                           WHEN strpos(pr.norm_number, {normLower}) > 0 THEN 2
                           ELSE 3
                       END AS priority, 0::real AS similarity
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
                ORDER BY priority, day DESC NULLS LAST, id DESC
                LIMIT {limit}
            ), candidates AS (
                SELECT * FROM direct_hits
                UNION ALL
                SELECT d.id, d.entity_type, d.kind, d.number, d.day, d.partner_title, d.amount, d.status,
                       4, word_similarity({anchor}, d.partner_title)
                FROM accounting.document_register d
                JOIN accounting.documents src ON src.id = d.id
                WHERE {anchor} <> '' AND NOT EXISTS (SELECT 1 FROM direct_hits)
                  AND src.partner_title IS NOT NULL AND {anchor} <% src.partner_title
                  AND d.partner_title %> ALL ({words})
            )
            SELECT id, entity_type, kind, number, day, partner_title, total, status
            FROM candidates
            ORDER BY priority, similarity DESC, day DESC NULLS LAST, id DESC
            LIMIT {limit}
            """).ToListAsync(ct);
    }
}
