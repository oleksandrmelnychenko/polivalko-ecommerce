using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog.Persistence;

internal sealed class ProductLabelSet
{
    private sealed record LabelJoinRow(
        Guid Id,
        string Name,
        string Tone,
        string Kind,
        int? NewDays,
        int SortOrder,
        Guid? ProductId);

    private readonly IReadOnlyList<ProductLabel> _labels;
    private readonly Dictionary<Guid, HashSet<Guid>> _links;
    private readonly DateTimeOffset _now;

    private ProductLabelSet(IReadOnlyList<ProductLabel> labels, Dictionary<Guid, HashSet<Guid>> links, DateTimeOffset now)
    {
        _labels = labels;
        _links = links;
        _now = now;
    }

    public static async Task<ProductLabelSet> LoadAsync(PoliValkoDbContext db, IReadOnlyCollection<Guid> productIds, DateTimeOffset now, CancellationToken ct)
    {
        Guid[] ids = productIds.Count == 0 ? [] : productIds.Distinct().ToArray();
        var manualKind = nameof(LabelKind.Manual);
        var rows = await db.Database.SqlQuery<LabelJoinRow>($"""
            SELECT l.id,
                   l.name,
                   l.tone,
                   l.kind,
                   l.new_days,
                   l.sort_order,
                   link.product_id
            FROM catalog.product_labels l
            LEFT JOIN catalog.product_label_links link
                   ON link.label_id = l.id
                  AND l.kind = {manualKind}
                  AND link.product_id = ANY({ids})
            WHERE l.is_active
            ORDER BY l.sort_order, l.name, l.id
            """).ToListAsync(ct);

        var labels = new List<ProductLabel>();
        var seenLabels = new HashSet<Guid>();
        var linksByProduct = new Dictionary<Guid, HashSet<Guid>>();
        foreach (var row in rows)
        {
            if (seenLabels.Add(row.Id))
            {
                labels.Add(new ProductLabel
                {
                    Id = row.Id,
                    Name = row.Name,
                    Tone = Enum.Parse<LabelTone>(row.Tone),
                    Kind = Enum.Parse<LabelKind>(row.Kind),
                    NewDays = row.NewDays,
                    SortOrder = row.SortOrder,
                    IsActive = true,
                });
            }

            if (row.ProductId is { } productId)
            {
                if (!linksByProduct.TryGetValue(productId, out var set))
                {
                    set = [];
                    linksByProduct[productId] = set;
                }

                set.Add(row.Id);
            }
        }

        return new ProductLabelSet(labels, linksByProduct, now);
    }

    public IReadOnlyList<ProductLabel> For(Guid productId, decimal amount, decimal? oldAmount, DateTimeOffset createdAt)
    {
        if (_labels.Count == 0)
        {
            return [];
        }

        _links.TryGetValue(productId, out var linked);
        var result = new List<ProductLabel>(_labels.Count);
        foreach (var label in _labels)
        {
            if (label.AppliesTo(amount, oldAmount, createdAt, linked is not null && linked.Contains(label.Id), _now))
            {
                result.Add(label);
            }
        }

        return result;
    }
}
