namespace PoliValko.Ordering.Contracts;

public sealed record OrderPaymentTarget(Guid Id, string Number, decimal Total);
