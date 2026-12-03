namespace PoliValko.Delivery.Contracts;

public interface IDeliveryCheckout
{
    Task<bool> HasMethodAsync(DeliveryAvailability availability, CancellationToken ct);
}
