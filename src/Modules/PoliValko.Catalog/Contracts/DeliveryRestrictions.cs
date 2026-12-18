namespace PoliValko.Catalog.Contracts;

public static class DeliveryRestrictions
{
    public const string Standard = "standard";
    public const string NoPostomat = "no_postomat";
    public const string PickupOnly = "pickup_only";

    public static bool IsValid(string value) => value is Standard or NoPostomat or PickupOnly;

    public static string Strictest(IEnumerable<string> restrictions)
    {
        var result = Standard;
        foreach (var restriction in restrictions)
        {
            if (restriction == PickupOnly) return PickupOnly;
            if (restriction == NoPostomat) result = NoPostomat;
        }
        return result;
    }
}
