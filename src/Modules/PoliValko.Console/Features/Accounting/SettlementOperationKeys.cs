using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Console.Features.Accounting;

internal static class SettlementOperationKeys
{
    // Reserve the key in the posting transaction. A reversal removes the movement but keeps this key.
    internal static async Task<bool> ReserveAsync(PoliValkoDbContext db, string kind, Guid id, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.settlement_operation_keys(kind,id) VALUES({kind},{id})
            ON CONFLICT DO NOTHING
            """, ct) == 1;
}
