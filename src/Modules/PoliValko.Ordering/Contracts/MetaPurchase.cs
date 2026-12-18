using PoliValko.Infrastructure.Outbox;

namespace PoliValko.Ordering.Contracts;

public sealed record ConversionItem(string Id, int Quantity, decimal Price);

public sealed record MetaPurchase(
    string Pixel, string BrowserId, string UserAgent, string Number, long At, decimal Total, ConversionItem[] Items) : IOutboxMessage
{
    public static string Type => "ordering.meta-purchase";
}
