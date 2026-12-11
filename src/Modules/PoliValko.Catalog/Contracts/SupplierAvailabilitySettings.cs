namespace PoliValko.Catalog.Contracts;

public static class CheckoutShortagePolicies
{
    public const string AwaitingConfirmation = "awaiting_confirmation";
    public const string AllowImmediatePayment = "allow_immediate_payment";

    public static readonly string[] All = [AwaitingConfirmation, AllowImmediatePayment];

    public static bool IsValid(string? policy) =>
        policy is AwaitingConfirmation or AllowImmediatePayment;
}

public sealed record SupplierAvailabilitySettings(
    bool Enabled = true,
    bool ShowDeliveryNoteOnShop = true,
    string DefaultDeliveryNote = "відправлення 1–3 дні",
    string CheckoutPolicyWhenShort = CheckoutShortagePolicies.AwaitingConfirmation,
    bool DisallowUnprofitableOffers = true)
{
    public const string SettingsKey = "catalog.supplier-availability.v1";

    public static readonly SupplierAvailabilitySettings Default = new();
}
