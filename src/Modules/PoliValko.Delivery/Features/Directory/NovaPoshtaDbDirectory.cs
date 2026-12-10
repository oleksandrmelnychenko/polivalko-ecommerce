using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using PoliValko.Delivery.Contracts;
using PoliValko.Delivery.Domain;
using PoliValko.Delivery.Integrations.NovaPoshta;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Delivery.Features.Directory;

internal sealed class NovaPoshtaDbDirectory(PoliValkoDbContext db) : IDeliveryDirectory
{
    public const int PopularLimit = 8;

    public const int MinQueryLength = 2;

    private sealed record FuzzySettlementRow(string Ref, string Name, string Area);

    public async ValueTask<IReadOnlyList<Settlement>> SearchSettlementsAsync(string? query, int limit, CancellationToken ct)
    {
        var results = await SearchSettlements(db.Set<NpSettlement>().AsNoTracking(), query, limit).ToListAsync(ct);
        var (primary, variants) = NovaPoshtaSearchHelper.ExpandSettlementTerms(query);
        var cappedLimit = Math.Max(limit, 0);

        if (results.Count == 0 && cappedLimit > 0 && primary.Length >= 3)
        {
            var fuzzyTerm = variants.Length > 0 ? variants[0] : primary;
            var fuzzyRows = await db.Database.SqlQuery<FuzzySettlementRow>($"""
                SELECT s.ref, s.name, s.area
                FROM delivery.np_settlements s
                WHERE s.is_active = true
                  AND s.active_warehouse_count > 0
                  AND (
                      word_similarity({primary}, s.search_name) >= 0.45
                      OR word_similarity({fuzzyTerm}, s.search_name) >= 0.45
                  )
                ORDER BY
                    GREATEST(word_similarity({primary}, s.search_name), word_similarity({fuzzyTerm}, s.search_name)) DESC,
                    s.active_warehouse_count DESC,
                    s.name ASC,
                    s.ref ASC
                LIMIT {cappedLimit}
                """).ToListAsync(ct);

            foreach (var row in fuzzyRows)
            {
                results.Add(new Settlement(row.Ref, row.Name, row.Area));
            }
        }

        return results;
    }

    public async ValueTask<Settlement?> FindSettlementAsync(string reference, CancellationToken ct) =>
        await db.Set<NpSettlement>()
            .AsNoTracking()
            .Where(s => s.Ref == reference && s.IsActive)
            .Select(s => new Settlement(s.Ref, s.Name, s.Area))
            .FirstOrDefaultAsync(ct);

    public ValueTask<IReadOnlyList<Warehouse>?> GetWarehousesAsync(string settlementRef, string? query, CancellationToken ct) =>
        GetWarehousesAsync(settlementRef, query, type: null, limit: null, ct);

    public async ValueTask<IReadOnlyList<Warehouse>?> GetWarehousesAsync(
        string settlementRef,
        string? query,
        WarehouseType? type,
        int? limit,
        CancellationToken ct)
    {
        if (!await db.Set<NpSettlement>().AnyAsync(s => s.Ref == settlementRef && s.IsActive, ct))
        {
            return null;
        }

        return await WarehousesIn(db.Set<NpWarehouse>().AsNoTracking(), settlementRef, query, type, limit).ToListAsync(ct);
    }

    public async ValueTask<Warehouse?> FindWarehouseAsync(string reference, CancellationToken ct) =>
        await db.Set<NpWarehouse>()
            .AsNoTracking()
            .Where(w => w.Ref == reference && w.IsActive)
            .Select(w => new Warehouse(w.Ref, w.SettlementRef, w.Number, w.Name, w.Address, w.Type))
            .FirstOrDefaultAsync(ct);

    internal static IQueryable<Settlement> SearchSettlements(IQueryable<NpSettlement> source, string? query, int limit)
    {
        var (term, variants) = NovaPoshtaSearchHelper.ExpandSettlementTerms(query);
        var active = source.Where(s => s.IsActive && s.ActiveWarehouseCount > 0);

        IQueryable<NpSettlement> found;
        if (term.Length < MinQueryLength)
        {
            found = active
                .OrderByDescending(s => s.ActiveWarehouseCount)
                .ThenBy(s => s.Name)
                .ThenBy(s => s.Ref)
                .Take(Math.Clamp(limit, 0, PopularLimit));
        }
        else
        {
            var prefixPattern = NovaPoshtaText.EscapeLike(term) + "%";
            var containsPattern = "%" + NovaPoshtaText.EscapeLike(term) + "%";

            Expression<Func<NpSettlement, bool>> matchPred = s =>
                EF.Functions.Like(s.SearchName, containsPattern, SqlLike.Escape)
                || EF.Functions.ILike(s.Area, containsPattern, SqlLike.Escape);

            foreach (var variant in variants)
            {
                var varContains = "%" + NovaPoshtaText.EscapeLike(variant) + "%";
                matchPred = NovaPoshtaSearchHelper.OrElse(
                    matchPred,
                    s => EF.Functions.Like(s.SearchName, varContains, SqlLike.Escape)
                        || EF.Functions.ILike(s.Area, varContains, SqlLike.Escape));
            }

            var hasVariants = variants.Length > 0;
            found = active
                .Where(matchPred)
                .OrderBy(s =>
                    s.SearchName == term || (hasVariants && variants.Contains(s.SearchName))
                        ? 0
                        : EF.Functions.Like(s.SearchName, prefixPattern, SqlLike.Escape)
                            ? 1
                            : EF.Functions.Like(s.SearchName, containsPattern, SqlLike.Escape)
                                ? 2
                                : 3)
                .ThenByDescending(s => s.ActiveWarehouseCount)
                .ThenBy(s => s.Name)
                .ThenBy(s => s.Ref)
                .Take(Math.Max(limit, 0));
        }

        return found.Select(s => new Settlement(s.Ref, s.Name, s.Area));
    }

    internal static IQueryable<Warehouse> WarehousesIn(
        IQueryable<NpWarehouse> source,
        string settlementRef,
        string? query,
        WarehouseType? type = null,
        int? limit = null)
    {
        var warehouses = source.Where(w => w.SettlementRef == settlementRef && w.IsActive);
        if (type is { } wantedType)
        {
            warehouses = warehouses.Where(w => w.Type == wantedType);
        }

        var tokens = NovaPoshtaSearchHelper.ExpandWarehouseTokens(query);

        foreach (var (_, variants, exactNum) in tokens)
        {
            Expression<Func<NpWarehouse, bool>>? tokenPred = null;
            foreach (var variant in variants)
            {
                var pattern = SqlLike.Contains(variant);
                Expression<Func<NpWarehouse, bool>> pred = w => EF.Functions.Like(w.SearchText, pattern, SqlLike.Escape);
                tokenPred = tokenPred is null ? pred : NovaPoshtaSearchHelper.OrElse(tokenPred, pred);
            }

            if (exactNum is { } num)
            {
                Expression<Func<NpWarehouse, bool>> numPred = w => w.Number == num;
                tokenPred = tokenPred is null ? numPred : NovaPoshtaSearchHelper.OrElse(tokenPred, numPred);
            }

            if (tokenPred is not null)
            {
                warehouses = warehouses.Where(tokenPred);
            }
        }

        var exactNumber = NovaPoshtaSearchHelper.ExtractWarehouseNumber(query);
        IOrderedQueryable<NpWarehouse> ordered = exactNumber is { } wantedNumber
            ? warehouses
                .OrderBy(w => w.Number == wantedNumber ? 0 : 1)
                .ThenBy(w => w.Type == WarehouseType.Branch ? 0 : 1)
                .ThenBy(w => w.Number)
                .ThenBy(w => w.Name)
                .ThenBy(w => w.Ref)
            : warehouses
                .OrderBy(w => w.Type == WarehouseType.Branch ? 0 : 1)
                .ThenBy(w => w.Number)
                .ThenBy(w => w.Name)
                .ThenBy(w => w.Ref);

        IQueryable<NpWarehouse> limited = limit is { } maxCount
            ? ordered.Take(Math.Min(maxCount, 500))
            : ordered;

        return limited.Select(w => new Warehouse(w.Ref, w.SettlementRef, w.Number, w.Name, w.Address, w.Type));
    }
}
