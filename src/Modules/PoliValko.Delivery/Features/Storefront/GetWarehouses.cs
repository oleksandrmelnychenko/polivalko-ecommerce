using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using PoliValko.Delivery.Contracts;
using PoliValko.Infrastructure.Web;

namespace PoliValko.Delivery.Features.Storefront;

internal static class GetWarehouses
{
    public static async Task<Results<Ok<List<WarehouseDto>>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        string? settlementRef,
        string? q,
        string? type,
        int? limit,
        IDeliveryDirectory directory,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(settlementRef))
        {
            errors["settlementRef"] = ["Оберіть населений пункт."];
        }

        WarehouseType? typeFilter = null;
        if (!string.IsNullOrWhiteSpace(type))
        {
            switch (type.Trim().ToLowerInvariant())
            {
                case "branch":
                    typeFilter = WarehouseType.Branch;
                    break;
                case "postomat":
                    typeFilter = WarehouseType.Postomat;
                    break;
                default:
                    errors["type"] = ["Допустимі значення: branch, postomat."];
                    break;
            }
        }

        if (limit is <= 0)
        {
            errors["limit"] = ["Ліміт має бути додатним числом."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var warehouses = await directory.GetWarehousesAsync(settlementRef!.Trim(), q, typeFilter, limit, ct);
        if (warehouses is null)
        {
            return Problems.NotFound("delivery.settlement_not_found", "Населений пункт не знайдено", "Оберіть населений пункт зі списку.");
        }

        IEnumerable<Warehouse> filtered = warehouses;
        if (typeFilter is { } wantedType)
        {
            filtered = filtered.Where(w => w.Type == wantedType);
        }

        if (limit is { } maxCount)
        {
            filtered = filtered.Take(Math.Min(maxCount, 500));
        }

        return TypedResults.Ok(filtered.Select(w => new WarehouseDto(w.Ref, w.Number, w.Name, w.Address, w.Type)).ToList());
    }
}
