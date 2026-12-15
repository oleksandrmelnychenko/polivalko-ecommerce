namespace PoliValko.Catalog.Domain;

internal sealed record ProductIdentifiers(Guid Id, string? Code, string? Article)
{
    public static ProductIdentifiers Resolve(Guid id, string externalId, string? sourceCode, string sku, string? archiveArticle)
    {
        const string prefix = "dntrade-code:";
        var code = externalId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? externalId[prefix.Length..].Trim() : sourceCode?.Trim();
        var article = sku.Trim();
        if (article.Length == 0 || article == code) article = archiveArticle?.Trim() ?? "";
        return new(id, string.IsNullOrEmpty(code) ? null : code,
            string.IsNullOrEmpty(article) || article == code ? null : article);
    }
}
