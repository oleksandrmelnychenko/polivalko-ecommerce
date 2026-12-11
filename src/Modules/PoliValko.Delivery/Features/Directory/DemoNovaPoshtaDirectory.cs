using PoliValko.Delivery.Contracts;
using PoliValko.Delivery.Integrations.NovaPoshta;
using PoliValko.Infrastructure.Text.Search;

namespace PoliValko.Delivery.Features.Directory;

internal sealed class DemoNovaPoshtaDirectory : IDeliveryDirectory
{
    private static readonly Settlement[] Settlements =
    [
        new("demo-kyiv", "Київ", "Київська обл."),
        new("demo-bucha", "Буча", "Київська обл."),
        new("demo-irpin", "Ірпінь", "Київська обл."),
        new("demo-hostomel", "Гостомель", "Київська обл."),
        new("demo-vorzel", "Ворзель", "Київська обл."),
        new("demo-boryspil", "Бориспіль", "Київська обл."),
        new("demo-lviv", "Львів", "Львівська обл."),
        new("demo-odesa", "Одеса", "Одеська обл."),
        new("demo-dnipro", "Дніпро", "Дніпропетровська обл."),
        new("demo-kharkiv", "Харків", "Харківська обл."),
    ];

    private static readonly Warehouse[] Warehouses =
    [
        Branch("demo-kyiv", 1, "вул. Пирогівський шлях, 135"),
        Branch("demo-kyiv", 12, "вул. Велика Васильківська, 72"),
        Branch("demo-kyiv", 48, "просп. Берестейський, 67"),
        Postomat("demo-kyiv", 30215, "вул. Хрещатик, 22, у супермаркеті"),
        Postomat("demo-kyiv", 30477, "вул. Січових Стрільців, 37"),
        Branch("demo-bucha", 1, "вул. Енергетиків, 4"),
        Branch("demo-bucha", 2, "вул. Вокзальна, 61"),
        Branch("demo-bucha", 5, "бульв. Б. Хмельницького, 6"),
        Postomat("demo-bucha", 31008, "вул. Нове Шосе, 8"),
        Branch("demo-irpin", 1, "вул. Соборна, 105"),
        Branch("demo-irpin", 3, "вул. Університетська, 2"),
        Postomat("demo-irpin", 31120, "вул. Григорія Сковороди, 13"),
        Branch("demo-hostomel", 1, "вул. Свято-Покровська, 64"),
        Postomat("demo-hostomel", 31244, "вул. Рекунова, 2, у магазині"),
        Branch("demo-hostomel", 2, "вул. Остромирська, 50"),
        Branch("demo-vorzel", 1, "вул. Курортна, 17"),
        Branch("demo-vorzel", 2, "вул. Кленова, 3"),
        Postomat("demo-vorzel", 31390, "вул. Яблунська, 9"),
        Branch("demo-boryspil", 1, "вул. Київський шлях, 75"),
        Branch("demo-boryspil", 4, "вул. Головатого, 30"),
        Postomat("demo-boryspil", 31455, "вул. Глибоцька, 2"),
        Branch("demo-lviv", 1, "вул. Городоцька, 359"),
        Branch("demo-lviv", 15, "вул. Наукова, 7"),
        Branch("demo-lviv", 33, "просп. Червоної Калини, 62"),
        Postomat("demo-lviv", 32011, "вул. Шевченка, 60"),
        Branch("demo-odesa", 1, "вул. Базова, 16"),
        Branch("demo-odesa", 20, "вул. Канатна, 81"),
        Postomat("demo-odesa", 33102, "вул. Дерибасівська, 10"),
        Branch("demo-dnipro", 1, "вул. Сонячна Набережна, 114"),
        Branch("demo-dnipro", 9, "просп. Яворницького, 50"),
        Postomat("demo-dnipro", 34050, "вул. Робоча, 23"),
        Branch("demo-kharkiv", 1, "вул. Полтавський шлях, 182"),
        Branch("demo-kharkiv", 22, "просп. Науки, 44"),
        Postomat("demo-kharkiv", 35071, "вул. Сумська, 2"),
    ];

    public ValueTask<IReadOnlyList<Settlement>> SearchSettlementsAsync(string? query, int limit, CancellationToken ct)
    {
        var capped = Math.Max(limit, 0);
        var (primary, variants) = NovaPoshtaSearchHelper.ExpandSettlementTerms(query);
        if (primary.Length < NovaPoshtaDbDirectory.MinQueryLength)
        {
            IReadOnlyList<Settlement> popular = Settlements.Take(Math.Min(capped, NovaPoshtaDbDirectory.PopularLimit)).ToList();
            return ValueTask.FromResult(popular);
        }

        var terms = new List<string>(1 + variants.Length) { primary };
        terms.AddRange(variants);

        var scored = new List<(Settlement Settlement, int Rank, int Index)>();
        for (var i = 0; i < Settlements.Length; i++)
        {
            var s = Settlements[i];
            var name = NovaPoshtaText.Normalize(s.Name);
            var area = NovaPoshtaText.Normalize(s.Area);
            var rank = ScoreSettlement(name, area, terms);
            if (rank < int.MaxValue)
            {
                scored.Add((s, rank, i));
            }
        }

        IReadOnlyList<Settlement> result = scored
            .OrderBy(x => x.Rank)
            .ThenBy(x => x.Index)
            .ThenBy(x => x.Settlement.Ref, StringComparer.Ordinal)
            .Take(capped)
            .Select(x => x.Settlement)
            .ToList();
        return ValueTask.FromResult(result);
    }

    public ValueTask<Settlement?> FindSettlementAsync(string reference, CancellationToken ct) =>
        ValueTask.FromResult(Settlements.FirstOrDefault(s => s.Ref == reference));

    public ValueTask<IReadOnlyList<Warehouse>?> GetWarehousesAsync(string settlementRef, string? query, CancellationToken ct)
    {
        if (Settlements.All(s => s.Ref != settlementRef))
        {
            return ValueTask.FromResult<IReadOnlyList<Warehouse>?>(null);
        }

        var tokens = NovaPoshtaSearchHelper.ExpandWarehouseTokens(query);
        var exactNumber = NovaPoshtaSearchHelper.ExtractWarehouseNumber(query);

        var filtered = Warehouses
            .Where(w => w.SettlementRef == settlementRef)
            .Where(w =>
            {
                if (tokens.Count == 0)
                {
                    return true;
                }

                var haystack = NovaPoshtaText.Normalize($"{w.Number} {w.Name} {w.Address}");
                return tokens.All(t =>
                    (t.ExactNumber is { } num && w.Number == num)
                    || t.Variants.Any(v => haystack.Contains(v, StringComparison.Ordinal)));
            });

        var ordered = exactNumber is { } wanted
            ? filtered
                .OrderBy(w => w.Number == wanted ? 0 : 1)
                .ThenBy(w => w.Type == WarehouseType.Branch ? 0 : 1)
                .ThenBy(w => w.Number)
                .ThenBy(w => w.Name, UkrainianSort.IgnoreCase)
                .ThenBy(w => w.Ref, StringComparer.Ordinal)
            : filtered
                .OrderBy(w => w.Type == WarehouseType.Branch ? 0 : 1)
                .ThenBy(w => w.Number)
                .ThenBy(w => w.Name, UkrainianSort.IgnoreCase)
                .ThenBy(w => w.Ref, StringComparer.Ordinal);

        return ValueTask.FromResult<IReadOnlyList<Warehouse>?>(ordered.ToList());
    }

    public ValueTask<Warehouse?> FindWarehouseAsync(string reference, CancellationToken ct) =>
        ValueTask.FromResult(Warehouses.FirstOrDefault(w => w.Ref == reference));

    private static int ScoreSettlement(string name, string area, List<string> terms)
    {
        var best = int.MaxValue;
        for (var i = 0; i < terms.Count; i++)
        {
            var term = terms[i];
            var aliasPenalty = i == 0 ? 0 : 1;
            if (string.Equals(name, term, StringComparison.Ordinal))
            {
                best = Math.Min(best, aliasPenalty);
            }
            else if (name.StartsWith(term, StringComparison.Ordinal))
            {
                best = Math.Min(best, 2 + aliasPenalty);
            }
            else if (name.Contains(term, StringComparison.Ordinal))
            {
                best = Math.Min(best, 4 + aliasPenalty);
            }
            else if (area.Contains(term, StringComparison.Ordinal))
            {
                best = Math.Min(best, 6 + aliasPenalty);
            }
            else if (term.Length >= SearchFuzzyMatcher.MinFuzzyLength
                && SearchFuzzyMatcher.TryMatchPrefixOrWhole(term, name) is { } dist)
            {
                best = Math.Min(best, 8 + dist);
            }
        }

        return best;
    }

    private static Warehouse Branch(string settlementRef, int number, string address) =>
        new($"{settlementRef}-b{number}", settlementRef, number, $"Відділення №{number}", address, WarehouseType.Branch);

    private static Warehouse Postomat(string settlementRef, int number, string address) =>
        new($"{settlementRef}-p{number}", settlementRef, number, $"Поштомат №{number}", address, WarehouseType.Postomat);
}
