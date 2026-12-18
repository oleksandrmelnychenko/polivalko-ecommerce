using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using PoliValko.Infrastructure.Outbox;
using PoliValko.Infrastructure.Settings;
using PoliValko.Ordering.Features.Shop;

namespace PoliValko.Ordering.Features.Notifications;

internal sealed record ConversionItem(string Id, int Quantity, decimal Price);

internal sealed record MetaPurchase(
    string Pixel, string BrowserId, string UserAgent, string Number, long At, decimal Total, ConversionItem[] Items) : IOutboxMessage
{
    public static string Type => "ordering.meta-purchase";
}

internal sealed class SendMetaPurchase(
    ISettingsStore settings, IConfiguration configuration, IHttpClientFactory clients) : IOutboxHandler<MetaPurchase>
{
    public async Task HandleAsync(MetaPurchase message, CancellationToken cancellationToken)
    {
        var token = configuration["MetaConversions:AccessToken"];
        if (string.IsNullOrWhiteSpace(token)) return;
        var shop = await settings.GetAsync<ShopSettingsDto>(ShopSettingsStore.SettingsKey, cancellationToken, useCache: false);
        if (shop?.MetaPixelEnabled != true || shop.MetaPixelId != message.Pixel) return;
        var payload = new
        {
            event_name = "Purchase",
            event_id = "order-" + message.Number,
            event_time = message.At,
            action_source = "website",
            event_source_url = "https://www.poli-valko.com/checkout",
            user_data = new { fbp = message.BrowserId, client_user_agent = message.UserAgent },
            custom_data = new
            {
                currency = "UAH", value = message.Total, content_type = "product",
                content_ids = message.Items.Select(x => x.Id),
                contents = message.Items.Select(x => new { id = x.Id, quantity = x.Quantity, item_price = x.Price }),
            },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://graph.facebook.com/v24.0/{message.Pixel}/events");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new { data = new[] { payload } });
        using var client = clients.CreateClient(nameof(SendMetaPurchase));
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
