using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Console.Domain.PriceBenchmarks;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.Infrastructure.Web;

namespace PoliValko.Console.Features.PriceBenchmarks;

internal static class PriceBenchmarkEndpoints
{
    private const int MaxRefreshConcurrency = 4;
    private const int MaxBulkLinks = 500;
    private const int MaxDiscoveredItems = 500;
    private const decimal MaxPrice = 9_999_999_999.99m;

    public static RouteGroupBuilder Map(RouteGroupBuilder console)
    {
        var group = console.MapGroup("/price-benchmarks")
            .WithTags("Console")
            .RequireStaff(
                PermissionKeys.CatalogImportRun,
                PermissionKeys.ProductsEdit)
            .RequireAuthorization(StaffPolicies.Admin);

        group.MapGet("/sites", ListSitesAsync)
            .WithName("ConsoleListPriceBenchmarkSites")
            .WithSummary("Сайти конкурентів для звірки цін");

        group.MapPost("/sites", CreateSiteAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsoleCreatePriceBenchmarkSite")
            .WithSummary("Додати сайт конкурента для парсингу та звірки цін");

        group.MapPut("/sites/{siteId:guid}", UpdateSiteAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsoleUpdatePriceBenchmarkSite")
            .WithSummary("Оновити налаштування сайту конкурента та селектори парсингу")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/sites/{siteId:guid}", DeleteSiteAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsoleDeletePriceBenchmarkSite")
            .WithSummary("Видалити сайт конкурента та його прив'язки")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/parse-preview", ParsePreviewAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .RequireRateLimiting(RateLimitPolicies.Login)
            .WithName("ConsoleParseBenchmarkPreview")
            .WithSummary("Перевірити парсинг ціни та наявності за посиланням або HTML-фрагментом");

        group.MapGet("/workspaces", ListWorkspacesAsync)
            .WithName("ConsoleListPriceBenchmarkWorkspaces")
            .WithSummary("Збережені робочі таблиці звірки цін");

        group.MapGet("/workspaces/{workspaceId:guid}", GetWorkspaceAsync)
            .WithName("ConsoleGetPriceBenchmarkWorkspace")
            .WithSummary("Конфігурація робочої таблиці звірки цін, колонок та формули")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/workspaces", CreateWorkspaceAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsoleCreatePriceBenchmarkWorkspace")
            .WithSummary("Створити нову робочу таблицю звірки цін");

        group.MapPut("/workspaces/{workspaceId:guid}", UpdateWorkspaceAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsoleUpdatePriceBenchmarkWorkspace")
            .WithSummary("Зберегти фільтри, набір сайтів, конструктор колонок і формулу робочої таблиці")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/workspaces/{workspaceId:guid}", DeleteWorkspaceAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsoleDeletePriceBenchmarkWorkspace")
            .WithSummary("Видалити робочу таблицю звірки цін")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/workspaces/{workspaceId:guid}/matrix", GetWorkspaceMatrixAsync)
            .WithName("ConsoleGetPriceBenchmarkMatrix")
            .WithSummary("Матриця звірки цін з собівартістю, цінами конкурентів та розрахунком за формулою")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/links", UpsertLinkAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsoleUpsertCompetitorLink")
            .WithSummary("Прив'язати або оновити посилання на товар конкурента та спарсити ціну")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/links/{linkId:guid}", DeleteLinkAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsoleDeleteCompetitorLink")
            .WithSummary("Відв'язати посилання на товар конкурента")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/refresh", RefreshLinksAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .RequireRateLimiting(RateLimitPolicies.Login)
            .WithName("ConsoleRefreshCompetitorLinks")
            .WithSummary("Оновити ціни та наявність із сайтів конкурентів")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/discover-matches", DiscoverMatchesAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .RequireRateLimiting(RateLimitPolicies.Login)
            .WithName("ConsoleDiscoverBenchmarkMatches")
            .WithSummary("Масовий сканер категорії або YML/XML-фіду з автоматичним підбором товарів каталогу")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/links/bulk", BulkUpsertLinksAsync)
            .RequirePermission(PermissionKeys.CatalogImportRun)
            .WithName("ConsoleBulkUpsertCompetitorLinks")
            .WithSummary("Масове збереження прив'язок товарів до сайтів конкурентів")
            .ProducesProblem(StatusCodes.Status404NotFound);

        return console;
    }

    private static async Task<Ok<PriceBenchmarkSitesListDto>> ListSitesAsync(
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var sites = await db.Set<PriceBenchmarkSite>().AsNoTracking()
            .OrderBy(s => s.SortOrder)
            .ThenBy(s => s.Name)
            .ThenBy(s => s.Id)
            .ToListAsync(ct);

        var stats = await LoadSiteStatsAsync(db, sites.Select(s => s.Id).ToArray(), ct);
        var items = sites.Select(s => ToSiteDto(s, stats.GetValueOrDefault(s.Id))).ToList();
        return TypedResults.Ok(new PriceBenchmarkSitesListDto(items));
    }

    private static async Task<Results<Ok<PriceBenchmarkSiteDto>, ValidationProblem>> CreateSiteAsync(
        UpsertPriceBenchmarkSiteRequest request,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = ValidateSiteRequest(request, out var domain, out var normalizedBaseUrl, out var color);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var now = time.GetUtcNow();
        var site = new PriceBenchmarkSite
        {
            Id = Guid.CreateVersion7(),
            Name = request.Name.Trim(),
            Domain = domain,
            BaseUrl = normalizedBaseUrl,
            Color = color,
            IsEnabled = request.IsEnabled,
            SortOrder = request.SortOrder,
            ParserProfileJson = PriceBenchmarkJson.WriteParserProfile(request.ParserProfile),
            CreatedAt = now,
            UpdatedAt = now,
        };

        db.Add(site);
        audit.Record("console.price_benchmark_site_created", "PriceBenchmarkSite", site.Id.ToString(), new { site.Name, site.Domain });
        await db.SaveChangesAsync(ct);

        return TypedResults.Ok(ToSiteDto(site, default));
    }

    private static async Task<Results<Ok<PriceBenchmarkSiteDto>, ValidationProblem, ProblemHttpResult>> UpdateSiteAsync(
        Guid siteId,
        UpsertPriceBenchmarkSiteRequest request,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var site = await db.Set<PriceBenchmarkSite>().FirstOrDefaultAsync(s => s.Id == siteId, ct);
        if (site is null)
        {
            return SiteNotFound();
        }

        var errors = ValidateSiteRequest(request, out var domain, out var normalizedBaseUrl, out var color);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        site.Name = request.Name.Trim();
        site.Domain = domain;
        site.BaseUrl = normalizedBaseUrl;
        site.Color = color;
        site.IsEnabled = request.IsEnabled;
        site.SortOrder = request.SortOrder;
        site.ParserProfileJson = PriceBenchmarkJson.WriteParserProfile(request.ParserProfile);
        site.UpdatedAt = time.GetUtcNow();

        audit.Record("console.price_benchmark_site_updated", "PriceBenchmarkSite", site.Id.ToString(), new { site.Name, site.Domain });
        await db.SaveChangesAsync(ct);

        var stats = await LoadSiteStatsAsync(db, [site.Id], ct);
        return TypedResults.Ok(ToSiteDto(site, stats.GetValueOrDefault(site.Id)));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteSiteAsync(
        Guid siteId,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var site = await db.Set<PriceBenchmarkSite>().FirstOrDefaultAsync(s => s.Id == siteId, ct);
        if (site is null)
        {
            return SiteNotFound();
        }

        var workspaces = await db.Set<PriceBenchmarkWorkspace>().ToListAsync(ct);
        var now = time.GetUtcNow();
        foreach (var workspace in workspaces)
        {
            var siteIds = PriceBenchmarkJson.ReadSiteIds(workspace.SiteIdsJson);
            if (siteIds.Contains(siteId))
            {
                workspace.SiteIdsJson = PriceBenchmarkJson.WriteSiteIds(siteIds.Where(id => id != siteId));
                var formula = PriceBenchmarkJson.ReadFormula(workspace.FormulaJson);
                if (formula.SpecificSiteId == siteId)
                {
                    workspace.FormulaJson = PriceBenchmarkJson.WriteFormula(formula with { BaseSource = "min_competitor", SpecificSiteId = null });
                }

                workspace.UpdatedAt = now;
            }
        }

        db.Remove(site);
        audit.Record("console.price_benchmark_site_deleted", "PriceBenchmarkSite", siteId.ToString(), new { site.Name, site.Domain });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<ParsedOfferPreviewDto>, ValidationProblem>> ParsePreviewAsync(
        ParseBenchmarkPreviewRequest request,
        PoliValkoDbContext db,
        IPriceBenchmarkParserService parser,
        CancellationToken ct)
    {
        var hasUrl = !string.IsNullOrWhiteSpace(request.Url);
        var hasRaw = !string.IsNullOrWhiteSpace(request.RawContent);
        if (!hasUrl && !hasRaw)
        {
            return Invalid("url", "Вкажіть посилання на товар або вставте HTML-код для перевірки.");
        }

        if (hasUrl && (!PriceBenchmarkJson.TryExtractDomain(request.Url, out _, out var urlDomain) || request.Url!.Trim().Length > 2000))
        {
            return Invalid("url", "Вкажіть коректне посилання (http:// або https://).");
        }
        else
        {
            urlDomain = string.Empty;
        }

        var profile = request.ParserProfile;
        if (profile is null && request.SiteId is { } siteId && siteId != Guid.Empty)
        {
            var site = await db.Set<PriceBenchmarkSite>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == siteId, ct);
            if (site is not null)
            {
                profile = PriceBenchmarkJson.ReadParserProfile(site.ParserProfileJson);
            }
        }
        else if (profile is null && !string.IsNullOrEmpty(urlDomain))
        {
            var site = await db.Set<PriceBenchmarkSite>().AsNoTracking()
                .FirstOrDefaultAsync(s => s.Domain == urlDomain, ct);
            if (site is not null)
            {
                profile = PriceBenchmarkJson.ReadParserProfile(site.ParserProfileJson);
            }
        }

        var result = hasRaw
            ? parser.ParseHtmlOffer(request.RawContent!, hasUrl ? request.Url!.Trim() : "https://preview.local/", profile)
            : await parser.FetchAndParseOfferAsync(request.Url!.Trim(), profile, ct);

        return TypedResults.Ok(result);
    }

    private static async Task<Ok<PriceBenchmarkWorkspacesListDto>> ListWorkspacesAsync(
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var entities = await db.Set<PriceBenchmarkWorkspace>().AsNoTracking()
            .OrderByDescending(w => w.UpdatedAt)
            .ThenBy(w => w.Name)
            .ThenBy(w => w.Id)
            .ToListAsync(ct);

        var items = entities.Select(w =>
        {
            var scope = PriceBenchmarkJson.ReadScope(w.ScopeJson);
            var siteIds = PriceBenchmarkJson.ReadSiteIds(w.SiteIdsJson);
            return new PriceBenchmarkWorkspaceSummaryDto(
                w.Id,
                w.Name,
                w.Description,
                scope.CategoryId,
                siteIds.Count,
                w.UpdatedAt);
        }).ToList();

        return TypedResults.Ok(new PriceBenchmarkWorkspacesListDto(items));
    }

    private static async Task<Results<Ok<PriceBenchmarkWorkspaceDetailDto>, ProblemHttpResult>> GetWorkspaceAsync(
        Guid workspaceId,
        PoliValkoDbContext db,
        CancellationToken ct)
    {
        var workspace = await db.Set<PriceBenchmarkWorkspace>().AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (workspace is null)
        {
            return WorkspaceNotFound();
        }

        return TypedResults.Ok(ToWorkspaceDetailDto(workspace));
    }

    private static async Task<Results<Ok<PriceBenchmarkWorkspaceDetailDto>, ValidationProblem>> CreateWorkspaceAsync(
        UpsertPriceBenchmarkWorkspaceRequest request,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = ValidateWorkspaceRequest(request);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var now = time.GetUtcNow();
        var workspace = new PriceBenchmarkWorkspace
        {
            Id = Guid.CreateVersion7(),
            Name = request.Name.Trim(),
            Description = CleanDescription(request.Description),
            ScopeJson = PriceBenchmarkJson.WriteScope(request.Scope),
            SiteIdsJson = PriceBenchmarkJson.WriteSiteIds(request.SiteIds),
            TableConfigJson = PriceBenchmarkJson.WriteTableConfig(request.TableConfig),
            FormulaJson = PriceBenchmarkJson.WriteFormula(request.Formula),
            CreatedAt = now,
            UpdatedAt = now,
        };

        db.Add(workspace);
        audit.Record("console.price_benchmark_workspace_created", "PriceBenchmarkWorkspace", workspace.Id.ToString(), new { workspace.Name });
        await db.SaveChangesAsync(ct);

        return TypedResults.Ok(ToWorkspaceDetailDto(workspace));
    }

    private static async Task<Results<Ok<PriceBenchmarkWorkspaceDetailDto>, ValidationProblem, ProblemHttpResult>> UpdateWorkspaceAsync(
        Guid workspaceId,
        UpsertPriceBenchmarkWorkspaceRequest request,
        PoliValkoDbContext db,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var workspace = await db.Set<PriceBenchmarkWorkspace>().FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (workspace is null)
        {
            return WorkspaceNotFound();
        }

        var errors = ValidateWorkspaceRequest(request);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        workspace.Name = request.Name.Trim();
        workspace.Description = CleanDescription(request.Description);
        if (request.Scope is not null)
        {
            workspace.ScopeJson = PriceBenchmarkJson.WriteScope(request.Scope);
        }

        if (request.SiteIds is not null)
        {
            workspace.SiteIdsJson = PriceBenchmarkJson.WriteSiteIds(request.SiteIds);
        }

        if (request.TableConfig is not null)
        {
            workspace.TableConfigJson = PriceBenchmarkJson.WriteTableConfig(request.TableConfig);
        }

        if (request.Formula is not null)
        {
            workspace.FormulaJson = PriceBenchmarkJson.WriteFormula(request.Formula);
        }

        workspace.UpdatedAt = time.GetUtcNow();
        audit.Record("console.price_benchmark_workspace_updated", "PriceBenchmarkWorkspace", workspace.Id.ToString(), new { workspace.Name });
        await db.SaveChangesAsync(ct);

        return TypedResults.Ok(ToWorkspaceDetailDto(workspace));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteWorkspaceAsync(
        Guid workspaceId,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        var workspace = await db.Set<PriceBenchmarkWorkspace>().FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (workspace is null)
        {
            return WorkspaceNotFound();
        }

        db.Remove(workspace);
        audit.Record("console.price_benchmark_workspace_deleted", "PriceBenchmarkWorkspace", workspaceId.ToString(), new { workspace.Name });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<PriceBenchmarkMatrixDto>, ValidationProblem, ProblemHttpResult>> GetWorkspaceMatrixAsync(
        Guid workspaceId,
        PoliValkoDbContext db,
        ICatalogBenchmarkProducts catalogProducts,
        string? search = null,
        bool onlyLinked = false,
        string? sort = null,
        CancellationToken ct = default)
    {
        var hasExplicitSort = !string.IsNullOrWhiteSpace(sort);
        var normalizedSort = hasExplicitSort ? sort!.Trim().ToLowerInvariant() : "default";
        if (normalizedSort is not (
            "default" or "relevance" or "name_asc" or "name_desc" or "sku_asc" or "sku_desc"
            or "price_asc" or "price_desc" or "stock_desc" or "stock_asc"
            or "cost_asc" or "cost_desc" or "recommended_asc" or "recommended_desc"))
        {
            return Invalid("sort", "Допустимі значення: relevance, name_asc, name_desc, sku_asc, sku_desc, price_asc, price_desc, stock_desc, stock_asc, cost_asc, cost_desc, recommended_asc, recommended_desc.");
        }

        var workspaceEntity = await db.Set<PriceBenchmarkWorkspace>().AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (workspaceEntity is null)
        {
            return WorkspaceNotFound();
        }

        var workspace = ToWorkspaceDetailDto(workspaceEntity);
        var workspaceSiteIds = workspace.SiteIds;

        var activeSiteEntities = workspaceSiteIds.Count == 0
            ? []
            : await db.Set<PriceBenchmarkSite>().AsNoTracking()
                .Where(s => workspaceSiteIds.Contains(s.Id))
                .ToListAsync(ct);

        var siteById = activeSiteEntities.ToDictionary(s => s.Id);
        var orderedSites = workspaceSiteIds
            .Where(siteById.ContainsKey)
            .Select(id => siteById[id])
            .ToList();

        var activeSiteIdArray = orderedSites.Select(s => s.Id).ToArray();
        var siteStats = await LoadSiteStatsAsync(db, activeSiteIdArray, ct);
        var siteDtos = orderedSites
            .Select(s => ToSiteDto(s, siteStats.GetValueOrDefault(s.Id)))
            .ToList();

        var enabledSiteIds = orderedSites
            .Where(s => s.IsEnabled)
            .Select(s => s.Id)
            .ToHashSet();

        var scope = workspace.Scope;
        var products = await catalogProducts.QueryProductsAsync(
            new CatalogBenchmarkFilter(
                CategoryId: scope.CategoryId,
                IncludeSubcategories: scope.IncludeSubcategories,
                BrandIds: scope.BrandIds,
                OnlyInStock: scope.OnlyInStock,
                OnlyVisible: scope.OnlyVisible,
                Search: scope.Search,
                IncludedProductIds: scope.IncludedProductIds,
                ExcludedProductIds: scope.ExcludedProductIds),
            ct);

        var productIds = products.Select(p => p.ProductId).ToArray();
        var links = productIds.Length == 0 || activeSiteIdArray.Length == 0
            ? []
            : await db.Set<ProductCompetitorLink>().AsNoTracking()
                .Where(l => productIds.Contains(l.ProductId) && activeSiteIdArray.Contains(l.SiteId))
                .ToListAsync(ct);

        var linksByProduct = links
            .GroupBy(l => l.ProductId)
            .ToDictionary(g => g.Key, g => g.ToList());

        if (onlyLinked)
        {
            products = products
                .Where(p => linksByProduct.TryGetValue(p.ProductId, out var list) && list.Count > 0)
                .ToList();
            productIds = products.Select(p => p.ProductId).ToArray();
        }

        var purchaseCosts = await PurchaseCostLookup.GetLatestPurchaseCostsAsync(db, productIds, ct);

        Dictionary<Guid, int>? relevanceOrder = null;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var docs = products.Select(p =>
            {
                purchaseCosts.TryGetValue(p.ProductId, out var cost);
                var productLinks = linksByProduct.GetValueOrDefault(p.ProductId) ?? [];
                var secondaryCodes = new List<string>();
                if (!string.IsNullOrWhiteSpace(p.InternalCode)) secondaryCodes.Add(p.InternalCode);
                if (!string.IsNullOrWhiteSpace(p.NavkoloId))
                {
                    secondaryCodes.Add(p.NavkoloId);
                }

                foreach (var link in productLinks)
                {
                    if (!string.IsNullOrWhiteSpace(link.ExternalSku))
                    {
                        secondaryCodes.Add(link.ExternalSku);
                    }
                }

                var fields = new List<SearchFieldInput>
                {
                    new(SearchFieldKind.DisplayName, p.Name),
                    new(SearchFieldKind.Code, p.Sku),
                    new(SearchFieldKind.Code, p.NavkoloId),
                    new(SearchFieldKind.Slug, p.Slug),
                    new(SearchFieldKind.Brand, p.BrandName),
                    new(SearchFieldKind.CategoryDirect, p.CategoryName),
                    new(SearchFieldKind.CategoryAncestors, p.ParentCategoryName),
                    new(SearchFieldKind.Supplier, cost?.SupplierName),
                };

                foreach (var link in productLinks)
                {
                    if (!string.IsNullOrWhiteSpace(link.ExternalTitle))
                    {
                        fields.Add(new SearchFieldInput(SearchFieldKind.Other, link.ExternalTitle));
                    }

                    if (!string.IsNullOrWhiteSpace(link.ExternalSku))
                    {
                        fields.Add(new SearchFieldInput(SearchFieldKind.Code, link.ExternalSku));
                    }

                    if (!string.IsNullOrWhiteSpace(link.ProductUrl))
                    {
                        fields.Add(new SearchFieldInput(SearchFieldKind.Slug, link.ProductUrl));
                    }
                }

                return new SearchDocumentInput<Guid>(
                    Key: p.ProductId,
                    SortTitle: p.Name,
                    PrimaryCode: p.Sku,
                    Slug: p.Slug,
                    Barcodes: p.Barcodes,
                    SecondaryCodes: secondaryCodes,
                    Fields: fields);
            }).ToList();

            var searchResult = AnalyticalSearchScorer.Search(docs, term);
            relevanceOrder = new Dictionary<Guid, int>(searchResult.Hits.Count);
            for (var i = 0; i < searchResult.Hits.Count; i++)
            {
                relevanceOrder[searchResult.Hits[i].Key] = i;
            }

            products = products
                .Where(p => relevanceOrder.ContainsKey(p.ProductId))
                .ToList();
        }

        var siteIdStrings = orderedSites.ToDictionary(s => s.Id, s => s.Id.ToString());
        var rows = new List<PriceBenchmarkRowDto>(products.Count);
        var linkedProductsCount = 0;
        var withPurchaseCostCount = 0;
        var cheaperThanMarketCount = 0;
        var moreExpensiveThanMarketCount = 0;
        var parseErrorsCount = 0;

        foreach (var product in products)
        {
            purchaseCosts.TryGetValue(product.ProductId, out var costInfo);
            var productLinks = linksByProduct.GetValueOrDefault(product.ProductId) ?? [];

            var cellMap = new Dictionary<string, CompetitorCellDto>(productLinks.Count, StringComparer.Ordinal);
            var offerInputs = new List<CompetitorOfferInput>(productLinks.Count);

            foreach (var link in productLinks)
            {
                var cell = PriceBenchmarkJson.ToCellDto(link);
                var siteKey = siteIdStrings.TryGetValue(link.SiteId, out var cachedKey) ? cachedKey : link.SiteId.ToString();
                cellMap[siteKey] = cell;

                if (!string.IsNullOrWhiteSpace(link.LastError))
                {
                    parseErrorsCount++;
                }

                if (enabledSiteIds.Contains(link.SiteId))
                {
                    var hasManualOverride = link.ManualPriceOverride is > 0m;
                    var effectivePrice = hasManualOverride ? link.ManualPriceOverride : link.Price;
                    offerInputs.Add(new CompetitorOfferInput(link.SiteId, effectivePrice, link.InStock, hasManualOverride));
                }
            }

            if (offerInputs.Count > 0)
            {
                linkedProductsCount++;
            }

            if (costInfo?.PurchaseCost is > 0m)
            {
                withPurchaseCostCount++;
            }

            var formulaInput = new PriceBenchmarkFormulaInput(
                product.Price,
                product.OldPrice,
                costInfo?.PurchaseCost,
                offerInputs);

            var eligiblePrices = PriceBenchmarkFormulaCalculator.GetEligibleCompetitorPrices(
                offerInputs,
                workspace.Formula.IgnoreOutOfStockCompetitors);
            var formulaResult = PriceBenchmarkFormulaCalculator.Calculate(formulaInput, workspace.Formula, eligiblePrices);

            if (eligiblePrices.Count > 0)
            {
                var minMarket = eligiblePrices[0];
                if (product.Price < minMarket)
                {
                    cheaperThanMarketCount++;
                }
                else if (product.Price > minMarket)
                {
                    moreExpensiveThanMarketCount++;
                }
            }

            rows.Add(new PriceBenchmarkRowDto(
                product.ProductId,
                product.Sku,
                product.NavkoloId,
                product.Name,
                product.Slug,
                product.ImageUrl,
                product.CategoryId,
                product.CategoryName,
                product.ParentCategoryId,
                product.ParentCategoryName,
                product.BrandId,
                product.BrandName,
                product.AvailableStock,
                product.IsVisible,
                product.Price,
                product.OldPrice,
                product.PriceUpdatedAt,
                costInfo?.PurchaseCost,
                costInfo?.PurchaseDate,
                costInfo?.SupplierName,
                formulaResult.RecommendedPrice,
                formulaResult.RecommendedOldPrice,
                cellMap));
        }

        rows = normalizedSort switch
        {
            "relevance" when relevanceOrder is not null =>
                rows.OrderBy(r => relevanceOrder[r.ProductId]).ThenBy(r => r.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "default" when relevanceOrder is not null =>
                rows.OrderBy(r => relevanceOrder[r.ProductId]).ThenBy(r => r.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "name_asc" => rows.OrderBy(r => r.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "name_desc" => rows.OrderByDescending(r => r.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "sku_asc" => rows.OrderBy(r => r.Sku, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "sku_desc" => rows.OrderByDescending(r => r.Sku, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "price_asc" => rows.OrderBy(r => r.Price).ThenBy(r => r.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "price_desc" => rows.OrderByDescending(r => r.Price).ThenBy(r => r.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "stock_desc" => rows.OrderByDescending(r => r.AvailableStock).ThenBy(r => r.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "stock_asc" => rows.OrderBy(r => r.AvailableStock).ThenBy(r => r.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "cost_asc" => rows.OrderBy(r => r.PurchaseCost.HasValue ? 0 : 1).ThenBy(r => r.PurchaseCost ?? 0m).ThenBy(r => r.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "cost_desc" => rows.OrderBy(r => r.PurchaseCost.HasValue ? 0 : 1).ThenByDescending(r => r.PurchaseCost ?? 0m).ThenBy(r => r.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "recommended_asc" => rows.OrderBy(r => r.RecommendedPrice.HasValue ? 0 : 1).ThenBy(r => r.RecommendedPrice ?? 0m).ThenBy(r => r.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            "recommended_desc" => rows.OrderBy(r => r.RecommendedPrice.HasValue ? 0 : 1).ThenByDescending(r => r.RecommendedPrice ?? 0m).ThenBy(r => r.Name, UkrainianSort.NaturalIgnoreCase).ThenBy(r => r.ProductId).ToList(),
            _ => rows,
        };

        var summary = new PriceBenchmarkMatrixSummaryDto(
            TotalProducts: rows.Count,
            LinkedProducts: linkedProductsCount,
            WithPurchaseCost: withPurchaseCostCount,
            CheaperThanMarket: cheaperThanMarketCount,
            MoreExpensiveThanMarket: moreExpensiveThanMarketCount,
            ParseErrors: parseErrorsCount);

        return TypedResults.Ok(new PriceBenchmarkMatrixDto(workspace, siteDtos, rows, summary));
    }

    private static async Task<Results<Ok<CompetitorCellDto>, ValidationProblem, ProblemHttpResult>> UpsertLinkAsync(
        UpsertCompetitorLinkRequest request,
        PoliValkoDbContext db,
        ICatalogBenchmarkProducts catalogProducts,
        IPriceBenchmarkParserService parser,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (request.ProductId == Guid.Empty)
        {
            return Invalid("productId", "Вкажіть товар каталогу.");
        }

        if (request.SiteId == Guid.Empty)
        {
            return Invalid("siteId", "Вкажіть сайт конкурента.");
        }

        if (!PriceBenchmarkJson.TryExtractDomain(request.ProductUrl, out var parsedUri, out _)
            || parsedUri is null
            || request.ProductUrl.Trim().Length > 2000)
        {
            return Invalid("productUrl", "Вкажіть коректне посилання (http:// або https://) на товар конкурента.");
        }

        if (request.ManualPriceOverride is { } manual && (manual <= 0m || manual > MaxPrice || decimal.Round(manual, 2) != manual))
        {
            return Invalid("manualPriceOverride", "Ручна ціна має бути додатною з точністю до копійок.");
        }

        var site = await db.Set<PriceBenchmarkSite>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.SiteId, ct);
        if (site is null)
        {
            return SiteNotFound();
        }

        var existingProducts = await catalogProducts.GetProductsByIdsAsync([request.ProductId], ct);
        if (existingProducts.Count == 0)
        {
            return Problems.NotFound("catalog.product_not_found", "Товар не знайдено");
        }

        var now = time.GetUtcNow();
        var cleanUrl = parsedUri.ToString();

        var link = await db.Set<ProductCompetitorLink>()
            .FirstOrDefaultAsync(l => l.ProductId == request.ProductId && l.SiteId == request.SiteId, ct);

        var isNew = link is null;
        if (link is null)
        {
            link = new ProductCompetitorLink
            {
                Id = Guid.CreateVersion7(),
                ProductId = request.ProductId,
                SiteId = request.SiteId,
                ProductUrl = cleanUrl,
                ManualPriceOverride = request.ManualPriceOverride,
                Currency = "UAH",
                HistoryJson = "[]",
                UpdatedAt = now,
            };
            db.Add(link);
        }
        else
        {
            link.ProductUrl = cleanUrl;
            link.ManualPriceOverride = request.ManualPriceOverride;
            link.UpdatedAt = now;
        }

        if (request.ParseNow)
        {
            var profile = PriceBenchmarkJson.ReadParserProfile(site.ParserProfileJson);
            var parsed = await parser.FetchAndParseOfferAsync(cleanUrl, profile, ct);
            ApplyParsedOfferToLink(link, parsed, now);
        }
        else if (request.ManualPriceOverride is { } manualOverride)
        {
            var previousEffective = link.Price;
            if (previousEffective.HasValue && previousEffective.Value != manualOverride)
            {
                link.PreviousPrice = previousEffective;
            }

            link.SourceMethod ??= "manual";
            link.LastError = null;
            PriceBenchmarkJson.AppendHistorySnapshot(link, now, manualOverride, link.InStock);
        }

        audit.Record(
            isNew ? "console.price_benchmark_link_created" : "console.price_benchmark_link_updated",
            "ProductCompetitorLink",
            link.Id.ToString(),
            new { link.ProductId, link.SiteId, link.ProductUrl, link.ManualPriceOverride });

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(PriceBenchmarkJson.ToCellDto(link));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteLinkAsync(
        Guid linkId,
        PoliValkoDbContext db,
        IAuditLog audit,
        CancellationToken ct)
    {
        var link = await db.Set<ProductCompetitorLink>().FirstOrDefaultAsync(l => l.Id == linkId, ct);
        if (link is null)
        {
            return Problems.NotFound("console.price_benchmark_link_not_found", "Прив'язку до конкурента не знайдено");
        }

        db.Remove(link);
        audit.Record("console.price_benchmark_link_deleted", "ProductCompetitorLink", linkId.ToString(), new { link.ProductId, link.SiteId });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<RefreshCompetitorLinksResultDto>, ValidationProblem, ProblemHttpResult>> RefreshLinksAsync(
        RefreshCompetitorLinksRequest request,
        PoliValkoDbContext db,
        ICatalogBenchmarkProducts catalogProducts,
        IPriceBenchmarkParserService parser,
        TimeProvider time,
        CancellationToken ct)
    {
        var query = db.Set<ProductCompetitorLink>().AsQueryable();

        var explicitLinkIds = (request.LinkIds ?? []).Where(id => id != Guid.Empty).Distinct().ToArray();
        var explicitSiteIds = (request.SiteIds ?? []).Where(id => id != Guid.Empty).Distinct().ToArray();
        var explicitProductIds = (request.ProductIds ?? []).Where(id => id != Guid.Empty).Distinct().ToArray();

        if (request.WorkspaceId is { } workspaceId && workspaceId != Guid.Empty)
        {
            var workspaceEntity = await db.Set<PriceBenchmarkWorkspace>().AsNoTracking()
                .FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
            if (workspaceEntity is null)
            {
                return WorkspaceNotFound();
            }

            var workspaceSiteIds = PriceBenchmarkJson.ReadSiteIds(workspaceEntity.SiteIdsJson);
            if (workspaceSiteIds.Count > 0)
            {
                var wsSites = workspaceSiteIds.ToArray();
                query = query.Where(l => wsSites.Contains(l.SiteId));
            }

            if (explicitProductIds.Length == 0 && explicitLinkIds.Length == 0)
            {
                var scope = PriceBenchmarkJson.ReadScope(workspaceEntity.ScopeJson);
                var scopedProducts = await catalogProducts.QueryProductsAsync(
                    new CatalogBenchmarkFilter(
                        CategoryId: scope.CategoryId,
                        IncludeSubcategories: scope.IncludeSubcategories,
                        BrandIds: scope.BrandIds,
                        OnlyInStock: scope.OnlyInStock,
                        OnlyVisible: scope.OnlyVisible,
                        Search: scope.Search,
                        IncludedProductIds: scope.IncludedProductIds,
                        ExcludedProductIds: scope.ExcludedProductIds),
                    ct);
                var scopedIds = scopedProducts.Select(p => p.ProductId).ToArray();
                query = query.Where(l => scopedIds.Contains(l.ProductId));
            }
        }

        if (explicitLinkIds.Length > 0)
        {
            query = query.Where(l => explicitLinkIds.Contains(l.Id));
        }

        if (explicitSiteIds.Length > 0)
        {
            query = query.Where(l => explicitSiteIds.Contains(l.SiteId));
        }

        if (explicitProductIds.Length > 0)
        {
            query = query.Where(l => explicitProductIds.Contains(l.ProductId));
        }

        if (explicitLinkIds.Length == 0)
        {
            var enabledIds = await db.Set<PriceBenchmarkSite>().AsNoTracking()
                .Where(s => s.IsEnabled)
                .Select(s => s.Id)
                .ToArrayAsync(ct);
            if (enabledIds.Length == 0)
            {
                return TypedResults.Ok(new RefreshCompetitorLinksResultDto(0, 0, 0, []));
            }

            query = query.Where(l => enabledIds.Contains(l.SiteId));
        }

        var links = await query.ToListAsync(ct);
        if (links.Count == 0)
        {
            return TypedResults.Ok(new RefreshCompetitorLinksResultDto(0, 0, 0, []));
        }

        var siteIds = links.Select(l => l.SiteId).Distinct().ToArray();
        var sites = await db.Set<PriceBenchmarkSite>().AsNoTracking()
            .Where(s => siteIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, ct);

        var profilesBySite = sites.ToDictionary(
            kvp => kvp.Key,
            kvp => PriceBenchmarkJson.ReadParserProfile(kvp.Value.ParserProfileJson));

        var workItems = links
            .Select(l => (l.Id, l.ProductUrl, Profile: profilesBySite.GetValueOrDefault(l.SiteId)))
            .ToList();

        var parsedByLinkId = new ConcurrentDictionary<Guid, ParsedOfferPreviewDto>();
        using var semaphore = new SemaphoreSlim(MaxRefreshConcurrency);

        var tasks = workItems.Select(async item =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                var parsed = await parser.FetchAndParseOfferAsync(item.ProductUrl, item.Profile, ct);
                parsedByLinkId[item.Id] = parsed;
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);

        var now = time.GetUtcNow();
        var succeeded = 0;
        var failed = 0;
        var updatedCells = new List<CompetitorCellDto>(links.Count);

        foreach (var link in links)
        {
            if (parsedByLinkId.TryGetValue(link.Id, out var parsed))
            {
                ApplyParsedOfferToLink(link, parsed, now);
                if (parsed.Success && parsed.Price is > 0m)
                {
                    succeeded++;
                }
                else
                {
                    failed++;
                }
            }
            else
            {
                failed++;
            }

            updatedCells.Add(PriceBenchmarkJson.ToCellDto(link));
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new RefreshCompetitorLinksResultDto(links.Count, succeeded, failed, updatedCells));
    }

    private static async Task<Results<Ok<DiscoverBenchmarkMatchesResponseDto>, ValidationProblem, ProblemHttpResult>> DiscoverMatchesAsync(
        DiscoverBenchmarkMatchesRequest request,
        PoliValkoDbContext db,
        ICatalogBenchmarkProducts catalogProducts,
        IPriceBenchmarkParserService parser,
        CancellationToken ct)
    {
        if (request.SiteId == Guid.Empty)
        {
            return Invalid("siteId", "Оберіть сайт конкурента.");
        }

        if (string.IsNullOrWhiteSpace(request.SourceUrl) && string.IsNullOrWhiteSpace(request.RawContent))
        {
            return Invalid("sourceUrl", "Вкажіть посилання на категорію або прайс-лист (XML/YML), або вставте вміст для перевірки.");
        }

        var site = await db.Set<PriceBenchmarkSite>().AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == request.SiteId, ct);
        if (site is null)
        {
            return SiteNotFound();
        }

        CatalogBenchmarkFilter productFilter;
        if (request.WorkspaceId is { } workspaceId && workspaceId != Guid.Empty)
        {
            var workspace = await db.Set<PriceBenchmarkWorkspace>().AsNoTracking()
                .FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
            if (workspace is null)
            {
                return WorkspaceNotFound();
            }

            var scope = PriceBenchmarkJson.ReadScope(workspace.ScopeJson);
            productFilter = new CatalogBenchmarkFilter(
                CategoryId: request.CategoryId ?? scope.CategoryId,
                IncludeSubcategories: scope.IncludeSubcategories,
                BrandIds: scope.BrandIds,
                OnlyInStock: scope.OnlyInStock,
                OnlyVisible: scope.OnlyVisible,
                Search: scope.Search,
                IncludedProductIds: scope.IncludedProductIds,
                ExcludedProductIds: scope.ExcludedProductIds);
        }
        else
        {
            productFilter = new CatalogBenchmarkFilter(
                CategoryId: request.CategoryId,
                IncludeSubcategories: true);
        }

        var profile = PriceBenchmarkJson.ReadParserProfile(site.ParserProfileJson);
        var discovery = await parser.DiscoverFeedItemsAsync(
            request.SourceUrl,
            request.RawContent,
            site.BaseUrl,
            profile,
            ct);

        if (!discovery.Success)
        {
            return Invalid("sourceUrl", discovery.Error ?? "Не вдалося розібрати джерело товарів.");
        }

        var candidatePool = await catalogProducts.QueryProductsAsync(productFilter, ct);
        var discoveredSlice = discovery.Items.Take(MaxDiscoveredItems).ToList();
        var batchCandidates = parser.SuggestMatchesBatch(discoveredSlice, candidatePool, maxResults: 3);
        var matches = new List<DiscoveredCatalogMatchDto>(discoveredSlice.Count);

        for (var i = 0; i < discoveredSlice.Count; i++)
        {
            var item = discoveredSlice[i];
            matches.Add(new DiscoveredCatalogMatchDto(
                item.Url,
                item.Title,
                item.ExternalSku,
                item.Price,
                item.OldPrice,
                item.InStock,
                batchCandidates[i]));
        }

        return TypedResults.Ok(new DiscoverBenchmarkMatchesResponseDto(matches));
    }

    private static async Task<Results<Ok<BulkUpsertCompetitorLinksResultDto>, ValidationProblem, ProblemHttpResult>> BulkUpsertLinksAsync(
        BulkUpsertCompetitorLinksRequest request,
        PoliValkoDbContext db,
        ICatalogBenchmarkProducts catalogProducts,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var items = request.Items;
        if (items is null || items.Count is 0 or > MaxBulkLinks)
        {
            return Invalid("items", $"Оберіть від 1 до {MaxBulkLinks} прив'язок.");
        }

        var deduped = new Dictionary<(Guid ProductId, Guid SiteId), BulkCompetitorLinkItemRequest>();
        foreach (var item in items)
        {
            if (item is null || item.ProductId == Guid.Empty || item.SiteId == Guid.Empty)
            {
                return Invalid("items", "У кожному рядку мають бути вказані товар і сайт конкурента.");
            }

            if (!PriceBenchmarkJson.TryExtractDomain(item.ProductUrl, out _, out _) || item.ProductUrl.Trim().Length > 2000)
            {
                return Invalid("items", "У кожному рядку має бути коректне посилання (http:// або https://).");
            }

            if (item.InitialPrice is { } ip && (ip <= 0m || ip > MaxPrice))
            {
                return Invalid("items", "Початкова ціна має бути додатною.");
            }

            deduped[(item.ProductId, item.SiteId)] = item;
        }

        var siteIds = deduped.Keys.Select(k => k.SiteId).Distinct().ToArray();
        var existingSiteIds = await db.Set<PriceBenchmarkSite>().AsNoTracking()
            .Where(s => siteIds.Contains(s.Id))
            .Select(s => s.Id)
            .ToListAsync(ct);

        if (existingSiteIds.Count != siteIds.Length)
        {
            return SiteNotFound();
        }

        var productIds = deduped.Keys.Select(k => k.ProductId).Distinct().ToArray();
        var validProducts = await catalogProducts.GetProductsByIdsAsync(productIds, ct);
        var validProductIdSet = validProducts.Select(p => p.ProductId).ToHashSet();
        if (validProductIdSet.Count != productIds.Length)
        {
            return Problems.NotFound("catalog.product_not_found", "Один або кілька товарів каталогу не знайдено");
        }

        var existingLinks = await db.Set<ProductCompetitorLink>()
            .Where(l => productIds.Contains(l.ProductId) && siteIds.Contains(l.SiteId))
            .ToListAsync(ct);

        var existingByKey = existingLinks.ToDictionary(l => (l.ProductId, l.SiteId));
        var now = time.GetUtcNow();

        foreach (var (key, item) in deduped)
        {
            var cleanUrl = new Uri(item.ProductUrl.Trim()).ToString();
            var initialPrice = item.InitialPrice is { } ip ? decimal.Round(ip, 2, MidpointRounding.AwayFromZero) : (decimal?)null;
            decimal? initialOld = item.InitialOldPrice is { } iop && initialPrice.HasValue && iop > initialPrice.Value
                ? decimal.Round(iop, 2, MidpointRounding.AwayFromZero)
                : null;

            if (!existingByKey.TryGetValue(key, out var link))
            {
                link = new ProductCompetitorLink
                {
                    Id = Guid.CreateVersion7(),
                    ProductId = key.ProductId,
                    SiteId = key.SiteId,
                    ProductUrl = cleanUrl,
                    ExternalTitle = CleanText(item.ExternalTitle, 500),
                    ExternalSku = CleanText(item.ExternalSku, 200),
                    Price = initialPrice,
                    OldPrice = initialOld,
                    InStock = item.InitialInStock,
                    Currency = "UAH",
                    SourceMethod = initialPrice.HasValue ? "bulk_feed" : null,
                    LastParsedAt = initialPrice.HasValue ? now : null,
                    HistoryJson = "[]",
                    UpdatedAt = now,
                };

                if (initialPrice.HasValue)
                {
                    PriceBenchmarkJson.AppendHistorySnapshot(link, now, initialPrice, item.InitialInStock);
                }

                db.Add(link);
            }
            else
            {
                link.ProductUrl = cleanUrl;
                if (!string.IsNullOrWhiteSpace(item.ExternalTitle))
                {
                    link.ExternalTitle = CleanText(item.ExternalTitle, 500);
                }

                if (!string.IsNullOrWhiteSpace(item.ExternalSku))
                {
                    link.ExternalSku = CleanText(item.ExternalSku, 200);
                }

                if (initialPrice.HasValue)
                {
                    if (link.Price.HasValue && link.Price.Value != initialPrice.Value)
                    {
                        link.PreviousPrice = link.Price;
                    }

                    link.Price = initialPrice;
                    link.OldPrice = initialOld;
                    link.InStock = item.InitialInStock ?? link.InStock;
                    link.SourceMethod = "bulk_feed";
                    link.LastParsedAt = now;
                    link.LastError = null;
                    PriceBenchmarkJson.AppendHistorySnapshot(link, now, initialPrice, link.InStock);
                }

                link.UpdatedAt = now;
            }
        }

        audit.Record("console.price_benchmark_links_bulk_saved", "ProductCompetitorLink", null, new { saved = deduped.Count });
        await db.SaveChangesAsync(ct);

        return TypedResults.Ok(new BulkUpsertCompetitorLinksResultDto(deduped.Count));
    }

    private static void ApplyParsedOfferToLink(
        ProductCompetitorLink link,
        ParsedOfferPreviewDto parsed,
        DateTimeOffset now)
    {
        link.UpdatedAt = now;

        if (parsed.Success && parsed.Price is { } newPrice and > 0m)
        {
            if (link.Price.HasValue && link.Price.Value != newPrice)
            {
                link.PreviousPrice = link.Price;
            }

            link.Price = decimal.Round(newPrice, 2, MidpointRounding.AwayFromZero);
            link.OldPrice = parsed.OldPrice is { } old && old > link.Price
                ? decimal.Round(old, 2, MidpointRounding.AwayFromZero)
                : null;
            link.InStock = parsed.InStock;
            link.Currency = string.IsNullOrWhiteSpace(parsed.Currency) ? "UAH" : parsed.Currency.Trim().ToUpperInvariant();
            link.SourceMethod = CleanText(parsed.SourceMethod, 50);
            if (!string.IsNullOrWhiteSpace(parsed.Title))
            {
                link.ExternalTitle = CleanText(parsed.Title, 500);
            }

            if (!string.IsNullOrWhiteSpace(parsed.ExternalSku))
            {
                link.ExternalSku = CleanText(parsed.ExternalSku, 200);
            }

            link.LastParsedAt = now;
            link.LastError = null;
            PriceBenchmarkJson.AppendHistorySnapshot(link, now, link.Price, link.InStock);
        }
        else
        {
            link.LastError = CleanText(parsed.Error ?? "Не вдалося отримати ціну зі сторінки конкурента.", 1000);
        }
    }

    private static async Task<Dictionary<Guid, SiteLinkStats>> LoadSiteStatsAsync(
        PoliValkoDbContext db,
        Guid[] siteIds,
        CancellationToken ct)
    {
        if (siteIds.Length == 0)
        {
            return [];
        }

        var rows = await db.Set<ProductCompetitorLink>().AsNoTracking()
            .Where(l => siteIds.Contains(l.SiteId))
            .GroupBy(l => l.SiteId)
            .Select(g => new SiteLinkStats(
                g.Key,
                g.Count(),
                g.Max(x => x.LastParsedAt)))
            .ToListAsync(ct);

        return rows.ToDictionary(r => r.SiteId);
    }

    private static PriceBenchmarkSiteDto ToSiteDto(PriceBenchmarkSite site, SiteLinkStats? stats) =>
        new(
            site.Id,
            site.Name,
            site.Domain,
            site.BaseUrl,
            site.Color,
            site.IsEnabled,
            site.SortOrder,
            PriceBenchmarkJson.ReadParserProfile(site.ParserProfileJson),
            stats?.LinksCount ?? 0,
            stats?.LastParsedAt);

    private static PriceBenchmarkWorkspaceDetailDto ToWorkspaceDetailDto(PriceBenchmarkWorkspace workspace) =>
        new(
            workspace.Id,
            workspace.Name,
            workspace.Description,
            PriceBenchmarkJson.ReadScope(workspace.ScopeJson),
            PriceBenchmarkJson.ReadSiteIds(workspace.SiteIdsJson),
            PriceBenchmarkJson.ReadTableConfig(workspace.TableConfigJson),
            PriceBenchmarkJson.ReadFormula(workspace.FormulaJson),
            workspace.UpdatedAt);

    private static Dictionary<string, string[]> ValidateSiteRequest(
        UpsertPriceBenchmarkSiteRequest request,
        out string domain,
        out string normalizedBaseUrl,
        out string color)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        domain = string.Empty;
        normalizedBaseUrl = string.Empty;
        color = "#228be6";

        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200)
        {
            errors["name"] = ["Вкажіть назву сайту конкурента (до 200 символів)."];
        }

        if (!PriceBenchmarkJson.TryExtractDomain(request.BaseUrl, out var uri, out var extractedDomain)
            || uri is null
            || request.BaseUrl.Trim().Length > 1000)
        {
            errors["baseUrl"] = ["Вкажіть коректну базову адресу сайту (http:// або https://)."];
        }
        else
        {
            domain = extractedDomain;
            normalizedBaseUrl = uri.ToString();
        }

        if (!string.IsNullOrWhiteSpace(request.Color))
        {
            var trimmedColor = request.Color.Trim();
            if (trimmedColor.Length > 32)
            {
                errors["color"] = ["Колір сайту не може перевищувати 32 символи."];
            }
            else
            {
                color = trimmedColor;
            }
        }

        return errors;
    }

    private static Dictionary<string, string[]> ValidateWorkspaceRequest(UpsertPriceBenchmarkWorkspaceRequest request)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200)
        {
            errors["name"] = ["Вкажіть назву робочої таблиці (до 200 символів)."];
        }

        if (request.Description is { } desc && desc.Trim().Length > 1000)
        {
            errors["description"] = ["Опис не може перевищувати 1000 символів."];
        }

        if (request.Formula is { } formula)
        {
            if (!PriceBenchmarkFormulaCalculator.AllowedBaseSources.Contains(formula.BaseSource ?? string.Empty))
            {
                errors["formula.baseSource"] = ["Невідоме базове джерело формули."];
            }

            if (!PriceBenchmarkFormulaCalculator.AllowedRoundingModes.Contains(formula.RoundingMode ?? string.Empty))
            {
                errors["formula.roundingMode"] = ["Невідомий режим округлення."];
            }

            if (!PriceBenchmarkFormulaCalculator.AllowedOldPriceRules.Contains(formula.OldPriceRule ?? string.Empty))
            {
                errors["formula.oldPriceRule"] = ["Невідоме правило старої ціни."];
            }
        }

        return errors;
    }

    private static string? CleanDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        return description.Trim();
    }

    private static string? CleanText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static ProblemHttpResult SiteNotFound() =>
        Problems.NotFound("console.price_benchmark_site_not_found", "Сайт конкурента не знайдено");

    private static ProblemHttpResult WorkspaceNotFound() =>
        Problems.NotFound("console.price_benchmark_workspace_not_found", "Робочу таблицю звірки цін не знайдено");

    private sealed record SiteLinkStats(Guid SiteId, int LinksCount, DateTimeOffset? LastParsedAt);
}
