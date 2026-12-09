using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Identity.Features.Staff;

internal static class ListStaffUsers
{
    public static async Task<Ok<List<StaffUserDto>>> HandleAsync(
        string? q,
        string? role,
        bool? locked,
        PoliValkoDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var rows = await db.Users
            .AsNoTracking()
            .OrderBy(u => u.DisplayName)
            .ThenBy(u => u.UserName)
            .ThenBy(u => u.Id)
            .Select(u => new
            {
                u.Id,
                u.UserName,
                u.Email,
                u.DisplayName,
                u.LockoutEnd,
                u.TwoFactorEnabled,
                Role = (from link in db.UserRoles
                        where link.UserId == u.Id
                        join r in db.Roles on link.RoleId equals r.Id
                        orderby r.IsSuperuser descending, r.Id
                        select new { r.Id, r.DisplayName }).FirstOrDefault(),
            })
            .ToListAsync(ct);

        IEnumerable<StaffUserDto> users = rows.Select(u => new StaffUserDto(
            u.Id,
            u.Email ?? string.Empty,
            u.DisplayName,
            u.Role?.Id ?? string.Empty,
            u.Role?.DisplayName ?? string.Empty,
            u.LockoutEnd > now,
            u.TwoFactorEnabled,
            u.UserName ?? u.Email ?? string.Empty));

        if (locked is { } lockedFilter)
        {
            users = users.Where(u => u.LockedOut == lockedFilter);
        }

        if (!string.IsNullOrWhiteSpace(role))
        {
            var wantedRole = role.Trim();
            users = users.Where(u =>
                string.Equals(u.RoleId, wantedRole, StringComparison.OrdinalIgnoreCase)
                || string.Equals(u.RoleName, wantedRole, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var trimmed = q.Trim();
            var list = users.ToList();
            var docs = list.Select(u => new SearchDocumentInput<string>(
                Key: u.Id,
                SortTitle: u.DisplayName,
                PrimaryCode: u.UserName,
                Fields:
                [
                    new SearchFieldInput(SearchFieldKind.DisplayName, u.DisplayName),
                    new SearchFieldInput(SearchFieldKind.Code, u.UserName),
                    new SearchFieldInput(SearchFieldKind.Code, u.Email),
                    new SearchFieldInput(SearchFieldKind.Other, u.RoleName),
                    new SearchFieldInput(SearchFieldKind.Other, u.RoleId),
                ])).ToList();

            var searchResult = AnalyticalSearchScorer.Search(
                docs,
                trimmed,
                new SearchQueryOptions(MaxTokens: 6, EnableSynonyms: false, EnableBarcodeParsing: false));
            var rankById = new Dictionary<string, int>(searchResult.Hits.Count, StringComparer.Ordinal);
            for (var i = 0; i < searchResult.Hits.Count; i++)
            {
                rankById[searchResult.Hits[i].Key] = i;
            }

            // Preserve simple substring matching for partial emails (e.g. "@polivalko") as well.
            var norm = SearchTextNormalizer.Normalize(trimmed);
            foreach (var u in list)
            {
                if (!rankById.ContainsKey(u.Id)
                    && (SearchTextNormalizer.Normalize(u.UserName).Contains(norm, StringComparison.Ordinal)
                        || SearchTextNormalizer.Normalize(u.Email).Contains(norm, StringComparison.Ordinal)
                        || SearchTextNormalizer.Normalize(u.DisplayName).Contains(norm, StringComparison.Ordinal)
                        || SearchTextNormalizer.Normalize(u.RoleName).Contains(norm, StringComparison.Ordinal)))
                {
                    rankById[u.Id] = rankById.Count;
                }
            }

            users = list
                .Where(u => rankById.ContainsKey(u.Id))
                .OrderBy(u => rankById[u.Id])
                .ThenBy(u => u.Email, StringComparer.OrdinalIgnoreCase)
                .ThenBy(u => u.Id, StringComparer.Ordinal);
        }

        return TypedResults.Ok(users.ToList());
    }
}
