namespace PoliValko.Catalog.Contracts;

public sealed record CatalogFileOptions(string[] Fields, bool AllowCreate = false, CatalogFileSupplier? Supplier = null,
    Dictionary<int, CatalogFileCorrection>? Corrections = null);
public sealed record CatalogFileCorrection(bool Skip, Dictionary<string, string>? Values = null);
public sealed record CatalogFileSupplier(Guid PartnerId, DateOnly Day, string Document);
public sealed record CatalogFilePartner(Guid Id, string Title);
public sealed record CatalogFileRow(int Line, NavkoloProductRecord Product, Dictionary<string, string>? Problems = null);
public sealed record CatalogFileChange(int Line, string? Code, string? Name, string Action, string[] Details,
    Dictionary<string, string>? Values = null, Dictionary<string, string>? Problems = null);
public sealed record CatalogFilePreview(string? Token, List<CatalogFileChange> Rows, int Created, int Updated,
    int Unchanged, int Errors, int Linked);
