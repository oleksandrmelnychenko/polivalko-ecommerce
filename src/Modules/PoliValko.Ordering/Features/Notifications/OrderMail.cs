using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Notifications.Contracts;
using PoliValko.Ordering.Domain;

namespace PoliValko.Ordering.Features.Notifications;

internal sealed class OrderMail(ICustomerMailer mailer, IOptions<SiteOptions> site, ILogger<OrderMail> logger)
{
    private readonly List<Placed> _queued = [];

    public void Queue(Order order, string token, IReadOnlySet<Guid>? metres = null)
    {
        if (string.IsNullOrWhiteSpace(order.CustomerEmail))
        {
            return;
        }

        var link = site.Value.Url($"/order/{Uri.EscapeDataString(order.Number)}?token={Uri.EscapeDataString(token)}");
        var culture = System.Globalization.CultureInfo.GetCultureInfo("uk-UA");
        var summary = string.Join("\n", order.Items.Select(i =>
            $"{i.Name} · {i.Quantity} {(metres?.Contains(i.ProductId) == true ? "м" : "шт.")} × {i.UnitPrice.ToString("0.##", culture)} ₴"));
        _queued.Add(new Placed(order.CustomerEmail, order.CustomerName, order.Number, link, summary));
    }

    public async Task SendQueuedAsync()
    {
        var placed = _queued.ToArray();
        _queued.Clear();
        foreach (var mail in placed)
        {
            try
            {
                await mailer.SendOrderSummaryAsync(mail.To, mail.Name, mail.Number, mail.Link, mail.Summary, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Лист про замовлення {Number} не надіслано", mail.Number);
            }
        }
    }

    private sealed record Placed(string To, string Name, string Number, string Link, string Summary);
}
