namespace PoliValko.Infrastructure.Sync;

/// <summary>
/// Ukrainian names of background jobs and outbox operations, shown to staff in the console and in alerts
/// instead of technical keys such as <c>navkolo.price-stock</c> or <c>ordering.refund-requested</c>.
/// </summary>
public static class OperationTitles
{
    private static readonly Dictionary<string, string> JobTitles = new(StringComparer.Ordinal)
    {
        ["navkolo.price-stock"] = "Навколо: ціни й залишки",
        ["navkolo.catalog"] = "Навколо: каталог",
        ["navkolo.import"] = "Імпорт каталогу з файлу",
        ["dntrade.nightly-stock"] = "DNTrade: нічне оновлення (залишки, операції, каси)",
        ["dntrade.daytime-ops"] = "DNTrade: оперативне оновлення операцій і кас",
        ["catalog.supplier-freshness"] = "Постачальники: актуальність залишків",
        ["novaposhta.directory"] = "Нова пошта: довідник",
        ["payments.reconcile"] = "Звірка оплат",
        ["ordering.expire-unpaid"] = "Скасування прострочених замовлень",
    };

    private static readonly Dictionary<string, string> MessageTitles = new(StringComparer.Ordinal)
    {
        ["catalog.stock-availability-changed.v1"] = "Оновлення наявності товарів на вітрині",
        ["ordering.order-placed"] = "Сповіщення про нове замовлення",
        ["ordering.cancellation-requested.v1"] = "Скасування замовлення в Навколо",
        ["ordering.payment-cancellation-requested.v1"] = "Скасування неоплаченого рахунку",
        ["ordering.paid-after-cancel"] = "Сповіщення про оплату скасованого замовлення",
        ["ordering.export-requested"] = "Передача замовлення в Навколо",
        ["ordering.payment-succeeded"] = "Обробка успішної оплати",
        ["ordering.refund-requested"] = "Повернення коштів",
        ["ordering.fiscal-receipt-requested"] = "Фіскальний чек",
        ["content.service-request-submitted"] = "Сповіщення про заявку на послугу",
        ["integration.alert"] = "Сповіщення про збій інтеграції",
    };

    /// <summary>Ukrainian title of a background job; falls back to the key for jobs not listed here.</summary>
    public static string Job(string job) => JobTitles.GetValueOrDefault(job, job);

    /// <summary>Ukrainian title of an outbox operation; falls back to a neutral phrase for unknown types.</summary>
    public static string Message(string type) => MessageTitles.GetValueOrDefault(type, "Фонова операція");

    /// <summary>Shortens a technical error for a staff alert; the full text stays in the log and in the console.</summary>
    public static string ShortError(string? error, int max = 300)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return "без опису";
        }

        var text = error.Trim();
        return text.Length > max ? text[..max].TrimEnd() + "…" : text;
    }
}
