using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;
using PoliValko.Infrastructure.Storefront;
using PoliValko.Infrastructure.Sync;
using PoliValko.SharedKernel;

namespace PoliValko.Catalog.Features.Import;

internal sealed partial class CatalogImporter
{
    private IQueryable<CatalogFilePartner> Suppliers() => db.Database.SqlQuery<CatalogFilePartner>($"""
        SELECT p.id, p.title FROM accounting.partners p
        WHERE p.archived_at IS NULL AND p.merged_into IS NULL AND btrim(p.title)<>''
          AND (p.details->'category'->>'title'='Постачальники' OR EXISTS (
              SELECT 1 FROM accounting.purchase_lines pl WHERE pl.partner_id=p.id
                AND pl.kind='in' AND pl.cost_eligible))
        """);

    public Task<List<CatalogFilePartner>> FilePartnersAsync(CancellationToken ct) =>
        Suppliers().OrderBy(p => p.Title).ThenBy(p => p.Id).ToListAsync(ct);

    private sealed record ExistingLink(Guid ProductId, Guid PartnerId, string Document);
    private sealed record Link(Guid ProductId, string Code, string Name);

    private async Task AddLinksAsync(CatalogFileSupplier supplier, List<Link> links, CancellationToken ct)
    {
        var ids = links.Select(_ => Guid.CreateVersion7()).ToArray();
        var products = links.Select(l => l.ProductId).ToArray();
        var codes = links.Select(l => l.Code).ToArray();
        var names = links.Select(l => l.Name).ToArray();
        var added = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.product_supplier_links
                (id, product_id, product_code, product_name, partner_id, effective_day, document_reference)
            SELECT l.id, l.product_id, l.code, l.name, {supplier.PartnerId}, {supplier.Day}, {supplier.Document.Trim()}
            FROM unnest({ids}, {products}, {codes}, {names}) AS l(id,product_id,code,name)
            ON CONFLICT DO NOTHING
            """, ct);
        if (added != links.Count) throw new FormatException("Прив’язки змінилися. Повторіть перевірку.");
    }

    public async Task<CatalogFilePreview> ImportFileAsync(IReadOnlyList<CatalogFileRow> rows, CatalogFileOptions settings,
        string? confirmation, CancellationToken ct, bool legacy = false)
    {
        var committing = legacy || confirmation != null;
        if (rows.Count == 0 || settings.Fields == null || settings.Fields.Except(FileFields, StringComparer.Ordinal).Any()
            || settings.Fields.Length == 0 && !settings.AllowCreate && settings.Supplier == null)
            throw new FormatException("Перевірте вибір полів для імпорту.");
        var fields = settings.Fields.ToHashSet(StringComparer.Ordinal);
        var supplier = settings.Supplier;
        await using var tx = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(ct) : null;
        var exclusions = await ProductImportExclusions.LoadAsync(db, ct);
        var items = rows.Select(r => r with { Product = CatalogFileIndex.Normalize(r.Product) }).ToArray();
        var checkBarcodes = items.Any(r => r.Product.Barcode != null || r.Product.Attributes?.Count > 0);
        var index = await CatalogFileIndex.LoadAsync(db, !committing && checkBarcodes, ct);
        var ids = items.Select(r => index.Lookup(r.Product)).OfType<Guid>().Distinct().ToArray();
        if (committing)
        {
            await reservations.LockAsync(ids, ct);
            // Match manual catalog writes. Recheck all keys under the lock, including archived owners.
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE catalog.products IN SHARE ROW EXCLUSIVE MODE", ct);
            index = await CatalogFileIndex.LoadAsync(db, checkBarcodes, ct);
            if (items.Select(r => index.Lookup(r.Product)).OfType<Guid>().Except(ids).Any())
                throw new FormatException("Картки змінилися. Повторіть перевірку файлу.");
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM catalog.products WHERE id = ANY({ids}) ORDER BY id FOR UPDATE", ct);
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM catalog.product_prices WHERE product_id = ANY({ids}) ORDER BY product_id FOR UPDATE", ct);
        }

        var products = await db.Set<Product>().Include(p => p.Price).Include(p => p.Stock)
            .Include(p => p.Attributes).Include(p => p.Images).AsSplitQuery()
            .Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var categories = (await db.Set<Category>().AsNoTracking().Where(c => c.NavkoloRef != null).ToListAsync(ct))
            .ToLookup(c => c.NavkoloRef!, StringComparer.OrdinalIgnoreCase);
        var links = new List<Link>();
        Dictionary<Guid, ExistingLink> existing = [];
        string? title = null;
        if (supplier != null)
        {
            if (supplier.Day.Year < 1900 || supplier.Day > KyivTime.Today(time)
                || string.IsNullOrWhiteSpace(supplier.Document) || supplier.Document.Trim().Length > 200 || supplier.Document.Any(char.IsControl))
                throw new FormatException("Перевірте дату та номер документа постачальника.");
            title = await Suppliers().Where(p => p.Id == supplier.PartnerId).Select(p => p.Title).SingleOrDefaultAsync(ct)
                ?? throw new FormatException("Виберіть чинного постачальника.");
            existing = await db.Database.SqlQuery<ExistingLink>($"""
                SELECT product_id,partner_id,document_reference AS document FROM accounting.product_supplier_links
                WHERE product_id=ANY({ids}) AND effective_day={supplier.Day} AND revoked_at IS NULL
                """).ToDictionaryAsync(l => l.ProductId, ct);
        }

        var now = time.GetUtcNow();
        var results = new List<CatalogFileChange>(items.Length);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Bind<T>(T value) => hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(value));
        Bind(new { settings, title });
        foreach (var (line, input, problems) in items)
        {
            ct.ThrowIfCancellationRequested();
            var p = products.GetValueOrDefault(index.Lookup(input) ?? Guid.Empty);
            var code = input.SourceCode ?? p?.SourceCode ?? input.NavkoloId;
            var name = p?.Name ?? input.Name;
            var correction = settings.Corrections?.GetValueOrDefault(line);
            if (correction?.Skip == true || problems is { Count: > 0 })
            {
                var skipped = correction?.Skip == true;
                results.Add(new(line, code, name, skipped ? "skipped" : "error",
                    skipped ? ["Пропущено за вибором користувача"] : [.. problems!.Values], DraftValues(input), problems));
                continue;
            }
            void Error(string message) => results.Add(new(line, code, name, "error", [message], DraftValues(input)));
            var error = index.CheckIdentity(input, p, exclusions, settings.AllowCreate)
                ?? ValidateFileRow(input, p, fields.Contains("stock"));
            if (error != null) { Error(error); continue; }

            var attributes = input.Attributes ?? [];
            var barcodes = attributes.Where(a => CatalogFileIndex.IsBarcode(a.Name)).Select(a => a.Value.Trim())
                .Append(input.Barcode).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            if (barcodes.Length > 1) { Error("У рядку вказано кілька різних штрихкодів."); continue; }
            var r = input with
            {
                Sku = p == null ? input.Sku ?? input.SourceCode : input.Sku,
                Barcode = barcodes.FirstOrDefault(),
                Attributes = attributes.Where(a => !CatalogFileIndex.IsBarcode(a.Name)).ToList(),
            };
            Category? category = null;
            if (p == null || fields.Contains("group") && r.GroupRef != null)
            {
                var matches = categories[r.GroupRef!].ToArray();
                if (matches.Length != 1)
                {
                    Error(matches.Length == 0 ? $"Невідома група «{r.GroupRef}». Перевірте відповідність у категоріях."
                        : $"Кілька категорій для групи «{r.GroupRef}».");
                    continue;
                }
                category = matches[0];
            }
            var link = supplier != null;
            if (supplier != null && p != null && existing.TryGetValue(p.Id, out var current))
            {
                if (current.PartnerId != supplier.PartnerId || current.Document != supplier.Document.Trim())
                {
                    Error("Уже є інша прив’язка на цю дату.");
                    continue;
                }
                link = false;
            }
            error = index.CheckKeys(p == null || fields.Contains("sku") ? r.Sku : null,
                p == null || fields.Contains("barcode") ? r.Barcode : null, p);
            if (error != null) { Error(error); continue; }

            // Bind the review to the input and the relevant database snapshot. Exclude generated IDs and timestamps.
            Bind(new { line, input, category = category?.Id, id = p?.Id, updated = p?.UpdatedAt, price = p?.Price.UpdatedAt,
                stock = p?.Stock.UpdatedAt, reserved = p?.Stock.ReservedQuantity, warehouse = p?.Stock.WarehouseStoreId });
            var details = new List<string>();
            string action;
            if (p == null)
            {
                if (r.Barcode != null)
                {
                    if (r.Attributes.Count >= 50) { Error("Зі штрихкодом дозволено до 50 характеристик."); continue; }
                    r = r with { Attributes = [.. r.Attributes, new ProductAttributeDto("Штрихкод", r.Barcode)] };
                }
                var visible = !options.Value.HiddenNavkoloGroups.Contains(r.GroupRef!, StringComparer.OrdinalIgnoreCase);
                p = Create(r, category!.Id, ProductFieldWriter.UniqueSlug(r, index.Slugs), visible, now);
                if (committing) db.Add(p);
                action = "create";
                details.Add($"{category.Name} · {p.Sku} · {p.Price.Amount:0.00} грн · залишок {p.Stock.Quantity:0.###}");
                if (!visible) details.Add("Приховано");
                if (r.Barcode != null) details.Add($"Штрихкод {r.Barcode}");
            }
            else
            {
                var changed = UpdateFileFields(p, r, category, fields, details, now, legacy);
                action = changed || link ? "update" : "unchanged";
            }
            if (link)
            {
                links.Add(new(p.Id, code ?? "", p.Name));
                details.Add($"Постачальник → {title}");
            }
            results.Add(new(line, code, name, action, [.. details], correction == null ? null : DraftValues(input)));
        }

        int Count(string action) => results.Count(r => r.Action == action);
        var errors = Count("error");
        var changes = Count("create") + Count("update");
        foreach (var result in results) Bind(result);
        var token = errors == 0 && changes > 0 ? Convert.ToHexString(hash.GetHashAndReset()) : null;
        var preview = new CatalogFilePreview(token, results, Count("create"), Count("update"), Count("unchanged"), errors, links.Count);
        if (!committing)
        {
            db.ChangeTracker.Clear();
            return preview;
        }
        if (!legacy && (token == null || confirmation != token))
            throw new FormatException("Дані змінилися або є помилки. Повторіть перевірку файлу.");
        if (changes > 0)
        {
            ProductFieldWriter.AuditPrices(db, audit, "catalog.price_imported");
            await db.SaveChangesAsync(ct);
            if (links.Count > 0) await AddLinksAsync(supplier!, links, ct);
            await CatalogDictionarySync.SyncAttributesAsync(db, ct);
            await CatalogDictionarySync.SyncBrandsAsync(db, ct);
        }
        if (tx != null)
        {
            await tx.CommitAsync(ct);
            if (changes > 0)
                await storefront.InvalidateAsync([StorefrontTags.Catalog, StorefrontTags.Products, StorefrontTags.Collections], ct);
        }
        return preview;
    }
}
