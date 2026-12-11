using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PoliValko.Console.Features.PriceBenchmarks.Parsing;

public sealed class SmartProductMatcher
{
    private const double MinSuggestionConfidence = 0.35;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex MultiDiameterMmRegex = new(
        @"(?<!\d)(\d{1,3})(?:\s*[xх*×]\s*(\d{1,3}))+(?:\s*(?:мм|mm))\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex PipeByThreadComboRegex = new(
        @"(?<!\d)(12|16|17|20|25|32|40|50|63|75|90|110)\s*(?:мм|mm)?\s*[xх*×]\s*(1\s*[- ]\s*1/[24]|2\s*[- ]\s*1/2|1/[24]|3/[48]|[1-4]\s*(?:''|[""″”]|дюйм\w*))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex SingleDiameterMmRegex = new(
        @"(?:(?:Ø|ø|діаметр\s*|диаметр\s*|(?<![a-zа-яіїєґ])d\s*=?\s*)(\d{1,3}(?:[.,]\d)?)(?!\s*(?:м\b|бар|атм|шт|дюйм|[""″”]))|(?<![\d.,/])(\d{1,3}(?:[.,]\d)?)\s*(?:мм|mm)\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex CompoundInchThreadRegex = new(
        @"(?<![\d/])([12])\s*[- ]\s*(1/[24])(?![\d/])(?:\s*(?:''|[""″”]|дюйм\w*|inch\w*))?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex FractionInchThreadRegex = new(
        @"(?<![\d/\-])(1/4|3/8|1/2|3/4)(?![\d/\-])(?:\s*(?:''|[""″”]|дюйм\w*|inch\w*))?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex DecimalInchThreadRegex = new(
        @"(?<![\d/])(0[.,]5|0[.,]75|1[.,]25|1[.,]5)\s*(?:''|[""″”]|дюйм\w*|inch\w*)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex WholeInchThreadRegex = new(
        @"(?:(?<![\d.,/\-])([1-4])\s*(?:''|[""″”]|дюйм\w*|inch\w*)|(?:різьб\w*|резьб\w*)\s*([1-4])(?![\d.,/]))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex LengthMetersRegex = new(
        @"(?<![\d.,/])(\d+(?:[.,]\d+)?)\s*(?:м\.?п\.?|мп|метрів|метра|метр|м|m)(?![а-яіїєґa-z0-9²³])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex PressureBarRegex = new(
        @"(?:(?<![\d.,/])(\d+(?:[.,]\d+)?)\s*(?:бар|атм|bar|atm)\b|\bPN\s*(\d{1,2})\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex PackCountRegex = new(
        @"(?<![\d.,/])(\d+)\s*(?:шт\.?|штук|од\.?|pcs)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex FemaleThreadRegex = new(
        @"(?:(?<![а-яіїєґa-z])вр(?![а-яіїєґa-z])|внутр\w*\s+різьб\w*|внутр\w*\s+резьб\w*|вн\.?\s*різьб\w*)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex MaleThreadRegex = new(
        @"(?:(?<![а-яіїєґa-z])(?:зр|нр)(?![а-яіїєґa-z])|зовн\w*\s+різьб\w*|наруж\w*\s+резьб\w*|зовн\.?\s*різьб\w*)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex ModelTokenCandidateRegex = new(
        @"\b([A-Za-zА-Яа-яІіЇїЄєҐґ0-9]+(?:-[A-Za-zА-Яа-яІіЇїЄєҐґ0-9]+)*)\b",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Dictionary<string, string> BrandAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hunter"] = "hunter",
        ["хантер"] = "hunter",
        ["gardena"] = "gardena",
        ["гардена"] = "gardena",
        ["rainbird"] = "rain bird",
        ["рейнберд"] = "rain bird",
        ["рейнбірд"] = "rain bird",
        ["irritec"] = "irritec",
        ["іррітек"] = "irritec",
        ["ирритек"] = "irritec",
        ["unidelta"] = "unidelta",
        ["унідельта"] = "unidelta",
        ["унидельта"] = "unidelta",
        ["presto"] = "presto-ps",
        ["presto-ps"] = "presto-ps",
        ["престо"] = "presto-ps",
        ["престо-пс"] = "presto-ps",
        ["santehplast"] = "santehplast",
        ["сантехпласт"] = "santehplast",
        ["bradas"] = "bradas",
        ["брадас"] = "bradas",
        ["claber"] = "claber",
        ["клабер"] = "claber",
        ["karcher"] = "karcher",
        ["kärcher"] = "karcher",
        ["керхер"] = "karcher",
        ["pedrollo"] = "pedrollo",
        ["педролло"] = "pedrollo",
        ["aquatica"] = "aquatica",
        ["акватіка"] = "aquatica",
        ["акватика"] = "aquatica",
        ["fiskars"] = "fiskars",
        ["фіскарс"] = "fiskars",
        ["фискарс"] = "fiskars",
        ["evci"] = "evci",
    };

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "для", "під", "под", "від", "при", "або", "или", "та", "і", "й", "з", "із", "зі", "у", "в", "на", "по", "до", "за",
        "the", "for", "with", "and", "мм", "mm", "м", "мп", "шт", "уп", "бар", "атм", "bar", "дюйм", "дюйма", "дюйми",
        "поливу", "полива", "систем", "системи", "труби", "труб", "товар", "купити", "ціна",
    };

    private static readonly Dictionary<string, string> IrrigationSynonyms = new(StringComparer.Ordinal)
    {
        ["тройник"] = "трійник",
        ["трійник"] = "трійник",
        ["колено"] = "коліно",
        ["коліно"] = "коліно",
        ["кутник"] = "коліно",
        ["кут"] = "коліно",
        ["уголок"] = "коліно",
        ["угол"] = "коліно",
        ["відвід"] = "коліно",
        ["отвод"] = "коліно",
        ["соединитель"] = "зєднувач",
        ["зєднувач"] = "зєднувач",
        ["конектор"] = "конектор",
        ["коннектор"] = "конектор",
        ["шаровий"] = "кульов",
        ["шаровый"] = "кульов",
        ["шаровой"] = "кульов",
        ["кульовий"] = "кульов",
        ["кульова"] = "кульов",
        ["компрессионный"] = "компресійн",
        ["компрессионная"] = "компресійн",
        ["компресійний"] = "компресійн",
        ["компресійна"] = "компресійн",
        ["затискний"] = "компресійн",
        ["затискна"] = "компресійн",
        ["зажимной"] = "компресійн",
        ["зажимная"] = "компресійн",
        ["редукционный"] = "перехідн",
        ["редукційна"] = "перехідн",
        ["редукційний"] = "перехідн",
        ["перехідний"] = "перехідн",
        ["перехідна"] = "перехідн",
        ["переходной"] = "перехідн",
        ["переходная"] = "перехідн",
        ["капельная"] = "крапельн",
        ["капельный"] = "крапельн",
        ["капельного"] = "крапельн",
        ["крапельна"] = "крапельн",
        ["крапельний"] = "крапельн",
        ["крапельного"] = "крапельн",
        ["лента"] = "стрічк",
        ["стрічка"] = "стрічк",
        ["дождеватель"] = "дощувач",
        ["ороситель"] = "дощувач",
        ["зрошувач"] = "дощувач",
        ["дощувач"] = "дощувач",
        ["спринклер"] = "дощувач",
        ["сопло"] = "форсунк",
        ["форсунка"] = "форсунк",
        ["ротатор"] = "ротатор",
        ["rotator"] = "ротатор",
        ["фильтр"] = "фільтр",
        ["фільтр"] = "фільтр",
        ["сетчатый"] = "сітчаст",
        ["сітчастий"] = "сітчаст",
        ["дисковый"] = "дисков",
        ["дисковий"] = "дисков",
        ["седло"] = "врізк",
        ["сідло"] = "врізк",
        ["врезка"] = "врізк",
        ["врізка"] = "врізк",
        ["поливочный"] = "поливальн",
        ["поливочний"] = "поливальн",
        ["поливальний"] = "поливальн",
        ["электромагнитный"] = "електромагнітн",
        ["електромагнітний"] = "електромагнітн",
        ["пнд"] = "пе",
        ["пэт"] = "пе",
        ["поліетиленова"] = "пе",
        ["поліетиленовий"] = "пе",
        ["полиэтиленовая"] = "пе",
    };

    public IReadOnlyList<ProductMatchSuggestion> SuggestMatches(
        ParsedCatalogItemData externalItem,
        IReadOnlyList<CatalogProductCandidateInput> catalogProducts,
        int maxResults = 3)
    {
        ArgumentNullException.ThrowIfNull(externalItem);
        ArgumentNullException.ThrowIfNull(catalogProducts);

        if (maxResults <= 0 || catalogProducts.Count == 0)
        {
            return [];
        }

        var prepared = PrepareCatalogProfiles(catalogProducts);
        return SuggestMatchesCore(externalItem, prepared, maxResults);
    }

    public IReadOnlyList<IReadOnlyList<ProductMatchSuggestion>> SuggestMatchesBatch(
        IReadOnlyList<ParsedCatalogItemData> externalItems,
        IReadOnlyList<CatalogProductCandidateInput> catalogProducts,
        int maxResults = 3)
    {
        ArgumentNullException.ThrowIfNull(externalItems);
        ArgumentNullException.ThrowIfNull(catalogProducts);

        if (externalItems.Count == 0)
        {
            return [];
        }

        if (maxResults <= 0 || catalogProducts.Count == 0)
        {
            var empty = new IReadOnlyList<ProductMatchSuggestion>[externalItems.Count];
            Array.Fill(empty, Array.Empty<ProductMatchSuggestion>());
            return empty;
        }

        // Precompute catalog item profiles once across the whole batch instead of O(M * N) re-parsing.
        var prepared = PrepareCatalogProfiles(catalogProducts);
        var batch = new IReadOnlyList<ProductMatchSuggestion>[externalItems.Count];
        for (var i = 0; i < externalItems.Count; i++)
        {
            batch[i] = SuggestMatchesCore(externalItems[i], prepared, maxResults);
        }

        return batch;
    }

    private static (Guid ProductId, ItemProfile Profile)[] PrepareCatalogProfiles(
        IReadOnlyList<CatalogProductCandidateInput> catalogProducts)
    {
        var prepared = new (Guid ProductId, ItemProfile Profile)[catalogProducts.Count];
        for (var i = 0; i < catalogProducts.Count; i++)
        {
            var candidate = catalogProducts[i];
            prepared[i] = (
                candidate.ProductId,
                BuildItemProfile(
                    title: candidate.Name,
                    sku: candidate.Sku,
                    brandName: candidate.BrandName,
                    barcodes: candidate.Barcodes ?? []));
        }

        return prepared;
    }

    private static List<ProductMatchSuggestion> SuggestMatchesCore(
        ParsedCatalogItemData externalItem,
        (Guid ProductId, ItemProfile Profile)[] preparedCatalog,
        int maxResults)
    {
        var extProfile = BuildItemProfile(
            title: externalItem.Title,
            sku: externalItem.ExternalSku,
            brandName: null,
            barcodes: string.IsNullOrWhiteSpace(externalItem.Barcode) ? [] : [externalItem.Barcode]);

        var suggestions = new List<ProductMatchSuggestion>();

        for (var i = 0; i < preparedCatalog.Length; i++)
        {
            var (productId, candProfile) = preparedCatalog[i];
            var scored = ScoreCandidate(extProfile, candProfile);
            if (scored is null || scored.Value.Confidence < MinSuggestionConfidence)
            {
                continue;
            }

            suggestions.Add(new ProductMatchSuggestion(
                ProductId: productId,
                Confidence: Math.Round(Math.Clamp(scored.Value.Confidence, 0.0, 0.99), 2),
                MatchReason: scored.Value.Reason));
        }

        return suggestions
            .OrderByDescending(s => s.Confidence)
            .ThenBy(s => s.ProductId)
            .Take(maxResults)
            .ToList();
    }

    private static (double Confidence, string Reason)? ScoreCandidate(ItemProfile ext, ItemProfile cand)
    {
        // 1. Exact Barcode or Normalized SKU / vendorCode Match -> 0.98
        if (HasExactBarcodeMatch(ext, cand) || HasExactSkuMatch(ext, cand))
        {
            return (0.98, "Точний збіг артикула / штрихкоду");
        }

        // Evaluate technical dimension compatibility first.
        var specEval = CompareSpecs(ext.Specs, cand.Specs);

        // 2. Brand + Model Code Token Match -> 0.85 - 0.95 (unless hard dimension conflict)
        var sharedModels = IntersectModelCodes(ext, cand);
        var effectiveExtBrand = ext.Brand
            ?? (cand.Brand is not null && ContainsWholeWord(ext.LowerTitle, cand.Brand) ? cand.Brand : null);
        var brandMatches = effectiveExtBrand is not null
            && cand.Brand is not null
            && string.Equals(effectiveExtBrand, cand.Brand, StringComparison.Ordinal);

        if (sharedModels.Count > 0 && !specEval.HasHardConflict)
        {
            if (brandMatches)
            {
                var tokenSim = ComputeTokenSimilarity(ext.SemanticTokens, cand.SemanticTokens);
                var rawConf = 0.87 + Math.Min(0.06, tokenSim * 0.06) + Math.Min(0.02, specEval.MatchedDimensionsCount * 0.01);
                rawConf *= specEval.SoftPenaltyMultiplier;
                var clamped = Math.Clamp(rawConf, 0.85, 0.95);
                var displayBrand = CapitalizeBrand(cand.Brand!);
                return (clamped, $"Збіг бренду та моделі ({displayBrand} {sharedModels[0]})");
            }

            // Strong distinct model/article code match even when brand wasn't explicitly set on one side.
            if (sharedModels[0].Length >= 5)
            {
                var tokenSim = ComputeTokenSimilarity(ext.SemanticTokens, cand.SemanticTokens);
                if (tokenSim >= 0.25 || effectiveExtBrand is null || cand.Brand is null)
                {
                    var rawConf = (0.85 + Math.Min(0.05, tokenSim * 0.05)) * specEval.SoftPenaltyMultiplier;
                    if (rawConf >= MinSuggestionConfidence)
                    {
                        return (Math.Clamp(rawConf, 0.75, 0.91), $"Збіг коду моделі ({sharedModels[0]})");
                    }
                }
            }
        }

        // 3. Semantic Token Similarity + Strict Irrigation Dimension Compatibility
        var similarity = ComputeTokenSimilarity(ext.SemanticTokens, cand.SemanticTokens);
        if (similarity <= 0.05)
        {
            return null;
        }

        // Conflicting brand penalty when both specify known different brands.
        var brandMultiplier = 1.0;
        var brandBonus = 0.0;
        if (effectiveExtBrand is not null && cand.Brand is not null)
        {
            if (brandMatches)
            {
                brandBonus = 0.08;
            }
            else
            {
                brandMultiplier = 0.65;
            }
        }

        var baseScore = (similarity * 0.74) + brandBonus + specEval.MatchBonus;
        var finalScore = baseScore * brandMultiplier * specEval.HardPenaltyMultiplier * specEval.SoftPenaltyMultiplier;

        if (finalScore < MinSuggestionConfidence)
        {
            return null;
        }

        finalScore = Math.Min(finalScore, 0.89);

        var reason = specEval.MatchedSummary.Length > 0
            ? $"Схожість назви та характеристик ({specEval.MatchedSummary})"
            : brandMatches
                ? $"Схожість назви та бренду ({CapitalizeBrand(cand.Brand!)})"
                : "Схожість за назвою товару";

        return (finalScore, reason);
    }

    private static bool HasExactBarcodeMatch(ItemProfile ext, ItemProfile cand)
    {
        if (ext.NormalizedBarcodes.Count == 0 && cand.NormalizedBarcodes.Count == 0)
        {
            return false;
        }

        foreach (var eb in ext.NormalizedBarcodes)
        {
            if (cand.NormalizedBarcodes.Contains(eb)
                || (cand.SkuExact is not null && string.Equals(eb, cand.SkuCompact, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        if (ext.SkuCompact is { Length: >= 8 } && ext.SkuCompact.All(char.IsAsciiDigit))
        {
            if (cand.NormalizedBarcodes.Contains(ext.SkuCompact))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasExactSkuMatch(ItemProfile ext, ItemProfile cand)
    {
        if (string.IsNullOrWhiteSpace(ext.SkuExact) || string.IsNullOrWhiteSpace(cand.SkuExact))
        {
            return false;
        }

        if (string.Equals(ext.SkuExact, cand.SkuExact, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (ext.SkuCompact is { Length: >= 4 }
            && cand.SkuCompact is { Length: >= 4 }
            && string.Equals(ext.SkuCompact, cand.SkuCompact, StringComparison.OrdinalIgnoreCase))
        {
            var specCheck = CompareSpecs(ext.Specs, cand.Specs);
            return !specCheck.HasHardConflict;
        }

        return false;
    }

    private static List<string> IntersectModelCodes(ItemProfile ext, ItemProfile cand)
    {
        var matches = new List<string>();
        foreach (var code in ext.ModelCodes)
        {
            if (cand.ModelCodes.Contains(code))
            {
                matches.Add(code);
            }
        }

        // Also check if candidate SKU (length >= 4) appears as a model code in external title, or vice versa.
        if (matches.Count == 0)
        {
            if (cand.SkuCompact is { Length: >= 4 } && ext.ModelCodes.Contains(cand.SkuCompact))
            {
                matches.Add(cand.SkuExact ?? cand.SkuCompact);
            }
            else if (ext.SkuCompact is { Length: >= 4 } && cand.ModelCodes.Contains(ext.SkuCompact))
            {
                matches.Add(ext.SkuExact ?? ext.SkuCompact);
            }
        }

        return matches
            .OrderByDescending(m => m.Length)
            .ThenBy(m => m, StringComparer.Ordinal)
            .ToList();
    }

    private static bool ContainsWholeWord(string haystack, string needle)
    {
        if (string.IsNullOrEmpty(needle) || string.IsNullOrEmpty(haystack))
        {
            return false;
        }

        var idx = 0;
        while ((idx = haystack.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
        {
            var leftOk = idx == 0 || !char.IsLetterOrDigit(haystack[idx - 1]);
            var rightIdx = idx + needle.Length;
            var rightOk = rightIdx >= haystack.Length || !char.IsLetterOrDigit(haystack[rightIdx]);
            if (leftOk && rightOk)
            {
                return true;
            }

            idx += needle.Length;
        }

        return false;
    }

    private static SpecComparison CompareSpecs(IrrigationSpecs a, IrrigationSpecs b)
    {
        var hasDiameterConflict = false;
        var hasThreadConflict = false;
        var softPenalty = 1.0;
        var bonus = 0.0;
        var matchedParts = new List<string>(4);

        // 1. Pipe / fitting diameters (16мм vs 25мм is an absolute mismatch in irrigation!).
        if (a.DiametersMm.Count > 0 && b.DiametersMm.Count > 0)
        {
            if (a.DiametersMm.SetEquals(b.DiametersMm))
            {
                bonus += 0.14;
                matchedParts.Add($"{string.Join('×', a.DiametersMm)} мм");
            }
            else
            {
                hasDiameterConflict = true;
            }
        }
        else if (a.DiametersMm.Count != b.DiametersMm.Count)
        {
            // Slight caution if one specifies diameter and the other omits it completely.
            softPenalty *= 0.88;
        }

        // 2. Thread sizes (1/2" vs 3/4" vs 1" is an absolute mismatch!).
        if (a.ThreadsInch.Count > 0 && b.ThreadsInch.Count > 0)
        {
            if (a.ThreadsInch.SetEquals(b.ThreadsInch))
            {
                bonus += 0.12;
                matchedParts.Add($"{string.Join(", ", a.ThreadsInch)}\"");
            }
            else
            {
                hasThreadConflict = true;
            }
        }
        else if (a.ThreadsInch.Count != b.ThreadsInch.Count)
        {
            softPenalty *= 0.88;
        }

        // 3. Thread gender (ВР vs ЗР).
        if (a.HasFemaleThread != a.HasMaleThread && b.HasFemaleThread != b.HasMaleThread)
        {
            if (a.HasFemaleThread == b.HasFemaleThread)
            {
                bonus += 0.04;
                matchedParts.Add(a.HasFemaleThread ? "ВР" : "ЗР");
            }
            else
            {
                softPenalty *= 0.55;
            }
        }

        // 4. Roll / hose lengths (50м vs 100м).
        if (a.LengthsM.Count > 0 && b.LengthsM.Count > 0)
        {
            if (a.LengthsM.SetEquals(b.LengthsM))
            {
                bonus += 0.08;
                matchedParts.Add($"{string.Join('/', a.LengthsM)} м");
            }
            else
            {
                softPenalty *= 0.25;
            }
        }

        // 5. Operating pressure (6 бар vs 10 бар).
        if (a.PressuresBar.Count > 0 && b.PressuresBar.Count > 0)
        {
            if (a.PressuresBar.SetEquals(b.PressuresBar))
            {
                bonus += 0.06;
                matchedParts.Add($"{string.Join('/', a.PressuresBar)} бар");
            }
            else
            {
                softPenalty *= 0.35;
            }
        }

        // 6. Pack counts (10 шт vs 50 шт).
        if (a.PackCounts.Count > 0 && b.PackCounts.Count > 0)
        {
            if (a.PackCounts.SetEquals(b.PackCounts))
            {
                bonus += 0.05;
                matchedParts.Add($"{string.Join('/', a.PackCounts)} шт");
            }
            else
            {
                softPenalty *= 0.40;
            }
        }

        var hasHardConflict = hasDiameterConflict || hasThreadConflict;
        var hardMultiplier = hasHardConflict ? 0.12 : 1.0;

        return new SpecComparison(
            HasHardConflict: hasHardConflict,
            HardPenaltyMultiplier: hardMultiplier,
            SoftPenaltyMultiplier: softPenalty,
            MatchBonus: Math.Min(bonus, 0.24),
            MatchedDimensionsCount: matchedParts.Count,
            MatchedSummary: string.Join(", ", matchedParts));
    }

    private static double ComputeTokenSimilarity(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0)
        {
            return 0.0;
        }

        var intersection = 0;
        foreach (var token in a)
        {
            if (b.Contains(token))
            {
                intersection++;
            }
        }

        if (intersection == 0)
        {
            return 0.0;
        }

        var union = a.Count + b.Count - intersection;
        var jaccard = (double)intersection / union;
        var dice = (2.0 * intersection) / (a.Count + b.Count);

        // Blend Dice and Jaccard so verbose titles with extra adjectives still match core nouns cleanly.
        return (dice * 0.65) + (jaccard * 0.35);
    }

    private static ItemProfile BuildItemProfile(
        string? title,
        string? sku,
        string? brandName,
        IReadOnlyList<string> barcodes)
    {
        var safeTitle = title ?? string.Empty;
        var normalizedFractionTitle = NormalizeUnicodeFractions(safeTitle);
        var specs = ExtractIrrigationSpecs(normalizedFractionTitle);

        var (skuExact, skuCompact) = NormalizeSkuPair(sku);

        var normalizedBarcodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bc in barcodes)
        {
            var cleanedBc = NormalizeBarcode(bc);
            if (cleanedBc is not null)
            {
                normalizedBarcodes.Add(cleanedBc);
            }
        }

        var detectedBrand = NormalizeBrand(brandName) ?? DetectBrandFromTitle(normalizedFractionTitle);
        var modelCodes = ExtractModelCodes(normalizedFractionTitle, detectedBrand);
        if (skuCompact is { Length: >= 4 } && HasModelCodeShape(skuExact!))
        {
            modelCodes.Add(skuCompact);
            AddGardenaBaseCodeIfApplicable(skuExact!, modelCodes);
        }

        var semanticTokens = ExtractSemanticTokens(normalizedFractionTitle, detectedBrand);

        return new ItemProfile(
            LowerTitle: normalizedFractionTitle.ToLowerInvariant(),
            SkuExact: skuExact,
            SkuCompact: skuCompact,
            NormalizedBarcodes: normalizedBarcodes,
            Brand: detectedBrand,
            ModelCodes: modelCodes,
            SemanticTokens: semanticTokens,
            Specs: specs);
    }

    internal static IrrigationSpecs ExtractIrrigationSpecs(string rawText)
    {
        var text = NormalizeUnicodeFractions(rawText);
        var diameters = new SortedSet<string>(StringComparer.Ordinal);
        var threads = new SortedSet<string>(StringComparer.Ordinal);
        var lengths = new SortedSet<string>(StringComparer.Ordinal);
        var pressures = new SortedSet<string>(StringComparer.Ordinal);
        var packs = new SortedSet<string>(StringComparer.Ordinal);

        // 1. Multi-diameter fittings: "25х16х25 мм", "32x25 мм"
        foreach (Match m in MultiDiameterMmRegex.Matches(text))
        {
            foreach (Capture numCap in Regex.Matches(m.Value, @"\d{1,3}"))
            {
                if (TryFormatCanonicalNumber(numCap.Value, minVal: 3m, maxVal: 315m, out var d))
                {
                    diameters.Add(d);
                }
            }
        }

        // 2. Pipe x Thread combos even when "мм" is omitted after pipe size: "25 х 3/4", "16 x 1/2\""
        foreach (Match m in PipeByThreadComboRegex.Matches(text))
        {
            if (TryFormatCanonicalNumber(m.Groups[1].Value, minVal: 3m, maxVal: 315m, out var d))
            {
                diameters.Add(d);
            }

            var threadPart = NormalizeThreadToken(m.Groups[2].Value);
            if (threadPart is not null)
            {
                threads.Add(threadPart);
            }
        }

        // 3. Single diameters: "16мм", "25 мм", "Ø32"
        foreach (Match m in SingleDiameterMmRegex.Matches(text))
        {
            var rawVal = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (TryFormatCanonicalNumber(rawVal, minVal: 3m, maxVal: 315m, out var d))
            {
                diameters.Add(d);
            }
        }

        // 4. Thread sizes: compound ("1 1/4\"", "1-1/2\""), fractions ("1/2\"", "3/4\""), decimals ("0.75\""), whole ("1\"", "2\"")
        var workingForThreads = CompoundInchThreadRegex.Replace(text, m =>
        {
            threads.Add($"{m.Groups[1].Value} {m.Groups[2].Value}");
            return " ";
        });

        workingForThreads = FractionInchThreadRegex.Replace(workingForThreads, m =>
        {
            threads.Add(m.Groups[1].Value);
            return " ";
        });

        workingForThreads = DecimalInchThreadRegex.Replace(workingForThreads, m =>
        {
            var mapped = m.Groups[1].Value.Replace(',', '.') switch
            {
                "0.5" => "1/2",
                "0.75" => "3/4",
                "1.25" => "1 1/4",
                "1.5" => "1 1/2",
                _ => null,
            };
            if (mapped is not null)
            {
                threads.Add(mapped);
            }

            return " ";
        });

        foreach (Match m in WholeInchThreadRegex.Matches(workingForThreads))
        {
            var val = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (!string.IsNullOrEmpty(val))
            {
                threads.Add(val);
            }
        }

        // 5. Lengths in meters: "50м", "100 м"
        foreach (Match m in LengthMetersRegex.Matches(text))
        {
            if (TryFormatCanonicalNumber(m.Groups[1].Value, minVal: 0.5m, maxVal: 5000m, out var len))
            {
                lengths.Add(len);
            }
        }

        // 6. Pressures in bar / atm / PN: "6 бар", "PN10"
        foreach (Match m in PressureBarRegex.Matches(text))
        {
            var rawP = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (TryFormatCanonicalNumber(rawP, minVal: 0.5m, maxVal: 100m, out var bar))
            {
                pressures.Add(bar);
            }
        }

        // 7. Pack counts > 1: "10 шт", "50 шт"
        foreach (Match m in PackCountRegex.Matches(text))
        {
            if (int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 1)
            {
                packs.Add(count.ToString(CultureInfo.InvariantCulture));
            }
        }

        var hasFemale = FemaleThreadRegex.IsMatch(text);
        var hasMale = MaleThreadRegex.IsMatch(text);

        return new IrrigationSpecs(diameters, threads, lengths, pressures, packs, hasFemale, hasMale);
    }

    private static string NormalizeUnicodeFractions(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        return input
            .Replace("1¼", "1 1/4\"", StringComparison.Ordinal)
            .Replace("1½", "1 1/2\"", StringComparison.Ordinal)
            .Replace("¼", "1/4\"", StringComparison.Ordinal)
            .Replace("⅜", "3/8\"", StringComparison.Ordinal)
            .Replace("½", "1/2\"", StringComparison.Ordinal)
            .Replace("¾", "3/4\"", StringComparison.Ordinal);
    }

    private static string? NormalizeThreadToken(string raw)
    {
        var cleaned = raw.Trim().Trim('"', '\'', '″', '”');
        var dmIdx = cleaned.IndexOf("дюйм", StringComparison.OrdinalIgnoreCase);
        if (dmIdx > 0)
        {
            cleaned = cleaned[..dmIdx].Trim();
        }

        cleaned = Regex.Replace(cleaned, @"\s*-\s*", " ").Trim();
        return cleaned.Length > 0 ? cleaned : null;
    }

    private static bool TryFormatCanonicalNumber(string raw, decimal minVal, decimal maxVal, out string canonical)
    {
        canonical = string.Empty;
        var normalized = raw.Trim().Replace(',', '.');
        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d))
        {
            return false;
        }

        if (d < minVal || d > maxVal)
        {
            return false;
        }

        canonical = d == decimal.Truncate(d)
            ? decimal.Truncate(d).ToString(CultureInfo.InvariantCulture)
            : d.ToString("0.##", CultureInfo.InvariantCulture);
        return true;
    }

    private static (string? Exact, string? Compact) NormalizeSkuPair(string? rawSku)
    {
        var cleaned = PriceAndStockExtractor.CleanSku(rawSku);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return (null, null);
        }

        var upper = NormalizeLookalikeCodeChars(cleaned.Trim().ToUpperInvariant());
        var sb = new StringBuilder(upper.Length);
        foreach (var ch in upper)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
            }
        }

        var compact = sb.Length > 0 ? sb.ToString() : null;
        return (upper, compact);
    }

    private static string? NormalizeBarcode(string? rawBarcode)
    {
        if (string.IsNullOrWhiteSpace(rawBarcode))
        {
            return null;
        }

        var sb = new StringBuilder(rawBarcode.Length);
        foreach (var ch in rawBarcode)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(char.ToUpperInvariant(ch));
            }
        }

        return sb.Length >= 6 ? sb.ToString() : null;
    }

    private static string? NormalizeBrand(string? rawBrand)
    {
        if (string.IsNullOrWhiteSpace(rawBrand))
        {
            return null;
        }

        var trimmed = rawBrand.Trim();
        if (BrandAliases.TryGetValue(trimmed, out var canonical))
        {
            return canonical;
        }

        return trimmed.ToLowerInvariant();
    }

    private static string? DetectBrandFromTitle(string title)
    {
        var lower = title.ToLowerInvariant();
        if (lower.Contains("rain bird", StringComparison.Ordinal)
            || lower.Contains("рейн берд", StringComparison.Ordinal))
        {
            return "rain bird";
        }

        if (lower.Contains("evci plastik", StringComparison.Ordinal))
        {
            return "evci";
        }

        foreach (Match m in ModelTokenCandidateRegex.Matches(lower))
        {
            if (BrandAliases.TryGetValue(m.Value, out var brand))
            {
                return brand;
            }
        }

        return null;
    }

    private static HashSet<string> ExtractModelCodes(string text, string? detectedBrand)
    {
        // Strip dimension substrings first so "16мм", "PN10", "100м", "10шт" aren't treated as model codes.
        var stripped = MultiDiameterMmRegex.Replace(text, " ");
        stripped = SingleDiameterMmRegex.Replace(stripped, " ");
        stripped = LengthMetersRegex.Replace(stripped, " ");
        stripped = PressureBarRegex.Replace(stripped, " ");
        stripped = PackCountRegex.Replace(stripped, " ");

        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in ModelTokenCandidateRegex.Matches(stripped))
        {
            var token = m.Value.Trim('-');
            if (token.Length < 3)
            {
                continue;
            }

            if (BrandAliases.ContainsKey(token)
                || (detectedBrand is not null && token.Equals(detectedBrand, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (!HasModelCodeShape(token))
            {
                continue;
            }

            var homoglyphNormalized = NormalizeLookalikeCodeChars(token.ToUpperInvariant());
            var compact = homoglyphNormalized.Replace("-", string.Empty, StringComparison.Ordinal);
            if (compact.Length >= 3)
            {
                codes.Add(compact);
            }

            AddGardenaBaseCodeIfApplicable(homoglyphNormalized, codes);
        }

        return codes;
    }

    private static void AddGardenaBaseCodeIfApplicable(string upperCodeWithHyphens, HashSet<string> codes)
    {
        // Gardena / European catalog SKUs often end with "-20", "-29", "-32" packaging suffix (e.g., "18201-20" vs "18201").
        var dashIdx = upperCodeWithHyphens.IndexOf('-');
        if (dashIdx >= 4)
        {
            var prefix = upperCodeWithHyphens[..dashIdx];
            var suffix = upperCodeWithHyphens[(dashIdx + 1)..];
            if (prefix.All(char.IsAsciiDigit) && suffix.Length == 2 && suffix.All(char.IsAsciiDigit))
            {
                codes.Add(prefix);
            }
        }
    }

    private static bool HasModelCodeShape(string token)
    {
        var hasLetter = false;
        var hasDigit = false;
        var hasHyphen = false;
        var allAsciiUpperOrHyphen = true;

        foreach (var ch in token)
        {
            if (char.IsLetter(ch))
            {
                hasLetter = true;
                if (!char.IsAsciiLetterUpper(ch))
                {
                    allAsciiUpperOrHyphen = false;
                }
            }
            else if (char.IsDigit(ch))
            {
                hasDigit = true;
                allAsciiUpperOrHyphen = false;
            }
            else if (ch == '-')
            {
                hasHyphen = true;
            }
            else
            {
                allAsciiUpperOrHyphen = false;
            }
        }

        // Mixed letters + digits (e.g., MP2000, PGP-04, R-VAN18, МР2000)
        if (hasLetter && hasDigit)
        {
            // Ignore angle range tokens like "90-210" (digits only) or pure units
            return true;
        }

        // Pure 4-8 digit catalog codes (e.g., Gardena 18201, Hunter 1804 / 5004), excluding years 2020-2030 if standalone
        if (!hasLetter && hasDigit && !hasHyphen && token.Length is >= 4 and <= 8)
        {
            return true;
        }

        // Numeric hyphenated catalog codes like "18201-20", excluding angle ranges like "90-210" or "45-360"
        if (!hasLetter && hasDigit && hasHyphen)
        {
            var firstPart = token.Split('-')[0];
            return firstPart.Length >= 4;
        }

        // Uppercase hyphenated Latin model codes like "PGP-ADJ", "PRO-SPRAY", "HE-VAN"
        if (allAsciiUpperOrHyphen && hasHyphen && token.Length >= 5)
        {
            return true;
        }

        return false;
    }

    private static string NormalizeLookalikeCodeChars(string upper)
    {
        // Only convert Cyrillic homoglyphs when token looks like a model/SKU code (has digits, hyphen, or ASCII).
        if (!upper.Any(c => char.IsDigit(c) || c == '-' || char.IsAsciiLetter(c)))
        {
            return upper;
        }

        var sb = new StringBuilder(upper.Length);
        foreach (var ch in upper)
        {
            sb.Append(ch switch
            {
                'А' => 'A',
                'В' => 'B',
                'С' => 'C',
                'Е' => 'E',
                'Н' => 'H',
                'І' => 'I',
                'К' => 'K',
                'М' => 'M',
                'О' => 'O',
                'Р' => 'P',
                'Т' => 'T',
                'Х' => 'X',
                _ => ch,
            });
        }

        return sb.ToString();
    }

    private static HashSet<string> ExtractSemanticTokens(string text, string? detectedBrand)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        var cleaned = text.Replace("'", string.Empty, StringComparison.Ordinal)
            .Replace("’", string.Empty, StringComparison.Ordinal)
            .Replace("ʼ", string.Empty, StringComparison.Ordinal);

        foreach (Match m in Regex.Matches(cleaned, @"[A-Za-zА-Яа-яІіЇїЄєҐґ0-9]+", RegexOptions.None, RegexTimeout))
        {
            var raw = m.Value.ToLowerInvariant();
            if (raw.Length < 2 || StopWords.Contains(raw))
            {
                continue;
            }

            // Pure numbers are handled by IrrigationSpecs / ModelCodes so "16" doesn't pollute generic word similarity.
            if (raw.All(char.IsDigit))
            {
                continue;
            }

            if (BrandAliases.TryGetValue(raw, out var brandCanonical))
            {
                tokens.Add(brandCanonical);
                continue;
            }

            if (detectedBrand is not null && raw == detectedBrand)
            {
                tokens.Add(detectedBrand);
                continue;
            }

            if (IrrigationSynonyms.TryGetValue(raw, out var synonym))
            {
                tokens.Add(synonym);
                continue;
            }

            var stemmed = StemSlavicWord(raw);
            if (IrrigationSynonyms.TryGetValue(stemmed, out var stemmedSynonym))
            {
                tokens.Add(stemmedSynonym);
            }
            else if (stemmed.Length >= 2 && !StopWords.Contains(stemmed))
            {
                tokens.Add(stemmed);
            }
        }

        return tokens;
    }

    private static string StemSlavicWord(string lower)
    {
        if (lower.Length < 5 || lower.Any(char.IsAsciiLetter) || lower.Any(char.IsDigit))
        {
            return lower;
        }

        ReadOnlySpan<string> suffixes =
        [
            "ими", "ями", "ого", "ому", "ій", "ий", "ая", "яя", "ое", "ее", "ої",
            "ів", "ей", "ам", "ям", "ах", "ях", "ою", "ею", "ую", "юю",
            "а", "я", "о", "е", "и", "і", "у", "ю",
        ];

        foreach (var suffix in suffixes)
        {
            if (lower.Length - suffix.Length >= 4 && lower.EndsWith(suffix, StringComparison.Ordinal))
            {
                return lower[..^suffix.Length];
            }
        }

        return lower;
    }

    private static string CapitalizeBrand(string brand) =>
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase(brand);

    internal sealed record IrrigationSpecs(
        SortedSet<string> DiametersMm,
        SortedSet<string> ThreadsInch,
        SortedSet<string> LengthsM,
        SortedSet<string> PressuresBar,
        SortedSet<string> PackCounts,
        bool HasFemaleThread,
        bool HasMaleThread);

    private sealed record ItemProfile(
        string LowerTitle,
        string? SkuExact,
        string? SkuCompact,
        HashSet<string> NormalizedBarcodes,
        string? Brand,
        HashSet<string> ModelCodes,
        HashSet<string> SemanticTokens,
        IrrigationSpecs Specs);

    private readonly record struct SpecComparison(
        bool HasHardConflict,
        double HardPenaltyMultiplier,
        double SoftPenaltyMultiplier,
        double MatchBonus,
        int MatchedDimensionsCount,
        string MatchedSummary);
}
