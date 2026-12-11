namespace PoliValko.Ordering.Configuration;

public sealed class SellerOptions
{
    public string Name { get; set; } = "Реквізити продавця уточнюються";

    public string? TaxId { get; set; }

    public string? Address { get; set; }
}
