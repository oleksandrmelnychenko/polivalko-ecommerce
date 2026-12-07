namespace PoliValko.Catalog.Contracts;

public sealed record CategorySearchHit(
    Guid Id,
    string Slug,
    string Name,
    string Path,
    string? ParentName,
    int ProductCount,
    bool IsVisible);
