using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Sync;
using PoliValko.Navkolo.Contracts;

namespace PoliValko.Console.Features.Integration;

internal static class ListSyncRuns
{
    public static async Task<Ok<List<ImportRunDto>>> HandleAsync(string? job, string? status, PoliValkoDbContext db, CancellationToken ct)
    {
        var runs = db.Set<SyncRun>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(job))
        {
            var trimmedJob = job.Trim();
            runs = runs.Where(r => r.Job == trimmedJob);
        }

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<SyncRunStatus>(status.Trim(), ignoreCase: true, out var parsedStatus) && Enum.IsDefined(parsedStatus))
        {
            runs = runs.Where(r => r.Status == parsedStatus);
        }

        var rows = await runs.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(50).ToListAsync(ct);
        return TypedResults.Ok(rows.Select(ImportRunDto.From).ToList());
    }
}
