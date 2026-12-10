using PoliValko.Catalog.Contracts;
using PoliValko.Delivery.Contracts;
using PoliValko.Navkolo.Contracts;
using PoliValko.Ordering.Contracts;
using PoliValko.Payments.Contracts;

namespace PoliValko.Console.Features.Integration;

internal static class SyncJobTitles
{
    public static readonly Dictionary<string, string> All = new(StringComparer.Ordinal)
    {
        [NavkoloJobs.PriceStock] = "Navkolo: ціни й залишки",
        [NavkoloJobs.Catalog] = "Navkolo: каталог",
        [NavkoloJobs.Import] = "Імпорт каталогу з файлу",
        [NavkoloJobs.NightlyStock] = "DNTrade: нічне оновлення (залишки, операції, каси)",
        [NavkoloJobs.DaytimeOperations] = "DNTrade: оперативне оновлення операцій і кас",
        [CatalogJobs.SupplierFreshness] = "Постачальники: актуальність залишків",
        [DeliveryJobs.NovaPoshtaDirectory] = "Нова пошта: довідник",
        [PaymentJobs.Reconcile] = "Звірка оплат",
        [OrderingJobs.ExpireUnpaid] = "Скасування прострочених замовлень",
    };
}
