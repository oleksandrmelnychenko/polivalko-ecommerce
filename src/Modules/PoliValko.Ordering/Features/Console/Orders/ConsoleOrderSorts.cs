namespace PoliValko.Ordering.Features.Console.Orders;

public static class ConsoleOrderSorts
{
    public const string Newest = "newest";
    public const string Oldest = "oldest";
    public const string TotalDesc = "totalDesc";
    public const string TotalAsc = "totalAsc";
    public const string Relevance = "relevance";
    public const string NumberAsc = "number_asc";
    public const string NumberDesc = "number_desc";
    public const string CustomerAsc = "customer_asc";
    public const string CustomerDesc = "customer_desc";

    public static readonly IReadOnlyList<string> All =
        [Newest, Oldest, TotalDesc, TotalAsc, Relevance, NumberAsc, NumberDesc, CustomerAsc, CustomerDesc];
}
