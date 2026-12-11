using PoliValko.Catalog.Contracts;
using PoliValko.Delivery.Contracts;
using PoliValko.Infrastructure.Sync;
using PoliValko.Navkolo.Contracts;
using PoliValko.Ordering.Contracts;
using PoliValko.Payments.Contracts;

namespace PoliValko.Console.Features.Integration;

internal static class SyncJobTitles
{
    public static readonly Dictionary<string, string> All = new(StringComparer.Ordinal)
    {
        [NavkoloJobs.PriceStock] = OperationTitles.Job(NavkoloJobs.PriceStock),
        [NavkoloJobs.Catalog] = OperationTitles.Job(NavkoloJobs.Catalog),
        [NavkoloJobs.Import] = OperationTitles.Job(NavkoloJobs.Import),
        [NavkoloJobs.NightlyStock] = OperationTitles.Job(NavkoloJobs.NightlyStock),
        [NavkoloJobs.DaytimeOperations] = OperationTitles.Job(NavkoloJobs.DaytimeOperations),
        [CatalogJobs.SupplierFreshness] = OperationTitles.Job(CatalogJobs.SupplierFreshness),
        [DeliveryJobs.NovaPoshtaDirectory] = OperationTitles.Job(DeliveryJobs.NovaPoshtaDirectory),
        [PaymentJobs.Reconcile] = OperationTitles.Job(PaymentJobs.Reconcile),
        [OrderingJobs.ExpireUnpaid] = OperationTitles.Job(OrderingJobs.ExpireUnpaid),
    };
}
