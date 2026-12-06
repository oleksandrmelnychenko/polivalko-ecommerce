namespace PoliValko.Console.Domain.PriceBenchmarks;

public sealed class ProductCompetitorLink
{
    public Guid Id { get; init; }

    public Guid ProductId { get; init; }

    public Guid SiteId { get; init; }

    public required string ProductUrl { get; set; }

    public string? ExternalTitle { get; set; }

    public string? ExternalSku { get; set; }

    public decimal? Price { get; set; }

    public decimal? OldPrice { get; set; }

    public decimal? ManualPriceOverride { get; set; }

    public bool? InStock { get; set; }

    public string Currency { get; set; } = "UAH";

    public string? SourceMethod { get; set; }

    public DateTimeOffset? LastParsedAt { get; set; }

    public string? LastError { get; set; }

    public decimal? PreviousPrice { get; set; }

    public string HistoryJson { get; set; } = "[]";

    public DateTimeOffset UpdatedAt { get; set; }
}
