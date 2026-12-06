namespace PoliValko.Console.Domain.PriceBenchmarks;

public sealed class PriceBenchmarkSite
{
    public Guid Id { get; init; }

    public required string Name { get; set; }

    public required string Domain { get; set; }

    public required string BaseUrl { get; set; }

    public required string Color { get; set; }

    public bool IsEnabled { get; set; } = true;

    public int SortOrder { get; set; }

    public string ParserProfileJson { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }
}
