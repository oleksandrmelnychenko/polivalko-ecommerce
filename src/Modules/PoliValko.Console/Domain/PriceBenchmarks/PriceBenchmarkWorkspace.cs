namespace PoliValko.Console.Domain.PriceBenchmarks;

public sealed class PriceBenchmarkWorkspace
{
    public Guid Id { get; init; }

    public required string Name { get; set; }

    public string? Description { get; set; }

    public string ScopeJson { get; set; } = "{}";

    public string SiteIdsJson { get; set; } = "[]";

    public string TableConfigJson { get; set; } = "{}";

    public string FormulaJson { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }
}
