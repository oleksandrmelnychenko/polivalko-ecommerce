using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Content.Contracts;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Navkolo.Contracts;
using PoliValko.Ordering.Contracts;

namespace PoliValko.Console.Features.Summary;

internal static class GetConsoleSummary
{
    private sealed record InfraSummaryRow(int FailedOutbox, DateTimeOffset? LastSyncAt);

    public static async Task<Ok<ConsoleSummaryDto>> HandleAsync(
        PoliValkoDbContext db,
        [FromServices] IOrderReporting orders,
        [FromServices] IServiceRequestStats serviceRequests,
        ICatalogFreshness freshness,
        CancellationToken ct)
    {
        var byStatus = await orders.CountOpenByStatusAsync(ct);
        var newRequests = await serviceRequests.CountNewAsync(ct);
        var pendingRefunds = await orders.CountPendingRefundsAsync(ct);
        var failedStatus = nameof(OutboxStatus.Failed);
        var infra = await db.Database.SqlQuery<InfraSummaryRow>($"""
            SELECT (SELECT count(*)::int FROM integration.outbox_messages WHERE status = {failedStatus}) AS failed_outbox,
                   (SELECT max(last_success_at) FROM integration.sync_states WHERE job IN ({NavkoloJobs.PriceStock}, {NavkoloJobs.NightlyStock}, {NavkoloJobs.DaytimeOperations})) AS last_sync_at
            """).SingleAsync(ct);

        return TypedResults.Ok(new ConsoleSummaryDto(
            byStatus.GetValueOrDefault(OrderStatus.New),
            byStatus.GetValueOrDefault(OrderStatus.AwaitingPayment),
            byStatus.GetValueOrDefault(OrderStatus.AwaitingConfirmation),
            newRequests,
            pendingRefunds,
            infra.FailedOutbox,
            await freshness.IsFreshAsync(ct),
            infra.LastSyncAt));
    }
}
