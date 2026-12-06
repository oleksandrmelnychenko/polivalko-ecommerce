using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PoliValko.Console.Features.PriceBenchmarks.Parsing;

public sealed class HtmlOfferParser
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex TrailingCommaJsonRegex = new(
        @",(\s*[\}\]])",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex HeuristicSkuLabelRegex = new(
        @"(?:Артикул|Код\s+товару|Код\s+товара|Код|SKU)\s*[:#№]\s*([A-Za-zА-Яа-яІіЇїЄєҐґ0-9\-_./]{2,40})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly string[] HeuristicPriceSelectors =
    [
        "[data-qaid=\"product_price\"]",
        ".product-price__item",
        ".product-price__big",
        ".price-new",
        ".special-price .price",
        ".special-price",
        ".price ins .amount",
        ".price ins",
        ".product-price ins",
        ".summary ins",
        "ins .amount",
        ".current-price",
        ".actual-price",
        ".product__price-value",
        ".product__price",
        ".product-price",
        "#product-price",
        "#price",
        ".price",
    ];

    private static readonly string[] HeuristicOldPriceSelectors =
    [
        "[data-qaid=\"old_price\"]",
        "[data-qaid=\"price_without_discount\"]",
        ".product-price__old",
        ".product-price__small",
        ".price-old",
        ".old-price .price",
        ".old-price",
        ".regular-price",
        ".price del .amount",
        ".price del",
        ".product-price del",
        ".summary del",
        "del .amount",
        "del",
        "s.price",
    ];

    private static readonly string[] HeuristicAvailabilitySelectors =
    [
        "[data-qaid=\"presence_data\"]",
        ".product-presence",
        ".j-product-presence",
        ".product-header__availability",
        ".availability",
        ".stock-status",
        ".product-stock",
        ".stock",
        "[class*=\"availability\"]",
        "[class*=\"presence\"]",
    ];

    private static readonly string[] HeuristicSkuSelectors =
    [
        "[data-qaid=\"product_code\"]",
        "[data-qaid=\"product_sku\"]",
        ".product-header__code",
        ".product-code",
        ".sku_wrapper .sku",
        ".product-sku",
        ".sku",
    ];

    public ParsedOfferData ParseHtml(string html, string url, DomainParserProfileData? profile = null) =>
        ParseCore(html, url, profile, structuredOnly: false);

    internal ParsedOfferData ParseStructuredOnly(string html, string url, DomainParserProfileData? profile = null) =>
        ParseCore(html, url, profile, structuredOnly: true);

    private static ParsedOfferData ParseCore(
        string? html,
        string? url,
        DomainParserProfileData? profile,
        bool structuredOnly)
    {
        var safeUrl = url?.Trim() ?? string.Empty;
        var domain = PriceAndStockExtractor.ExtractDomain(safeUrl);

        if (string.IsNullOrWhiteSpace(html))
        {
            return new ParsedOfferData(
                Success: false,
                Url: safeUrl,
                Domain: domain,
                Title: null,
                ExternalSku: null,
                Price: null,
                OldPrice: null,
                Currency: "UAH",
                InStock: null,
                SourceMethod: null,
                Error: "Порожній HTML-вміст сторінки.");
        }

        var doc = HtmlMiniDom.Parse(html);

        var profileCandidate = HasProfileSelectors(profile)
            ? ExtractDomainProfile(doc, profile!)
            : LayerCandidate.Empty;
        var jsonLdCandidate = ExtractJsonLd(doc, profile);
        var microdataCandidate = ExtractMicrodata(doc, profile);
        var openGraphCandidate = ExtractOpenGraph(doc, profile);

        LayerCandidate[] structuredLayers =
        [
            profileCandidate,
            jsonLdCandidate,
            microdataCandidate,
            openGraphCandidate,
        ];

        var winning = PickWinningLayer(structuredLayers);
        if (winning is not null)
        {
            var fallbackHeuristicForMeta = structuredOnly ? LayerCandidate.Empty : ExtractMetadataFallbacks(doc, profile);
            return BuildOfferResult(
                safeUrl,
                domain,
                winning.Value,
                [.. structuredLayers, fallbackHeuristicForMeta]);
        }

        if (PriceAndStockExtractor.ContainsAntiBotChallengeMarkers(html))
        {
            return new ParsedOfferData(
                Success: false,
                Url: safeUrl,
                Domain: domain,
                Title: null,
                ExternalSku: null,
                Price: null,
                OldPrice: null,
                Currency: "UAH",
                InStock: null,
                SourceMethod: PriceAndStockExtractor.AntiBotErrorCode,
                Error: PriceAndStockExtractor.AntiBotErrorMessage);
        }

        if (structuredOnly)
        {
            return new ParsedOfferData(
                Success: false,
                Url: safeUrl,
                Domain: domain,
                Title: null,
                ExternalSku: null,
                Price: null,
                OldPrice: null,
                Currency: "UAH",
                InStock: null,
                SourceMethod: null,
                Error: "Структуровані дані про ціну відсутні.");
        }

        var heuristicCandidate = ExtractHeuristic(doc, profile);
        if (heuristicCandidate.Price is > 0m)
        {
            return BuildOfferResult(
                safeUrl,
                domain,
                heuristicCandidate,
                [.. structuredLayers, heuristicCandidate]);
        }

        return new ParsedOfferData(
            Success: false,
            Url: safeUrl,
            Domain: domain,
            Title: CoalesceTitle([.. structuredLayers, heuristicCandidate]),
            ExternalSku: CoalesceSku([.. structuredLayers, heuristicCandidate]),
            Price: null,
            OldPrice: null,
            Currency: "UAH",
            InStock: CoalesceStock([.. structuredLayers, heuristicCandidate]),
            SourceMethod: null,
            Error: "Не вдалося знайти ціну товару на сторінці.");
    }

    private static ParsedOfferData BuildOfferResult(
        string url,
        string? domain,
        LayerCandidate winner,
        ReadOnlySpan<LayerCandidate> allLayers)
    {
        var normalizedPrice = PriceAndStockExtractor.NormalizePrice(winner.Price);
        var rawOldPrice = winner.OldPrice;
        if (rawOldPrice is null)
        {
            foreach (var layer in allLayers)
            {
                if (layer.OldPrice is > 0m)
                {
                    rawOldPrice = layer.OldPrice;
                    break;
                }
            }
        }

        var normalizedOldPrice = PriceAndStockExtractor.NormalizeOldPrice(rawOldPrice, normalizedPrice);
        var currency = !string.IsNullOrWhiteSpace(winner.Currency) ? winner.Currency! : "UAH";
        var title = winner.Title ?? CoalesceTitle(allLayers);
        var sku = winner.ExternalSku ?? CoalesceSku(allLayers);
        var inStock = winner.InStock ?? CoalesceStock(allLayers);

        return new ParsedOfferData(
            Success: normalizedPrice is > 0m,
            Url: url,
            Domain: domain,
            Title: title,
            ExternalSku: sku,
            Price: normalizedPrice,
            OldPrice: normalizedOldPrice,
            Currency: currency,
            InStock: inStock,
            SourceMethod: winner.Method,
            Error: normalizedPrice is > 0m ? null : "Не вдалося розпізнати коректну ціну.");
    }

    private static LayerCandidate? PickWinningLayer(ReadOnlySpan<LayerCandidate> layers)
    {
        foreach (var layer in layers)
        {
            if (PriceAndStockExtractor.NormalizePrice(layer.Price) is > 0m)
            {
                return layer;
            }
        }

        return null;
    }

    private static string? CoalesceTitle(ReadOnlySpan<LayerCandidate> layers)
    {
        foreach (var layer in layers)
        {
            if (!string.IsNullOrWhiteSpace(layer.Title))
            {
                return layer.Title;
            }
        }

        return null;
    }

    private static string? CoalesceSku(ReadOnlySpan<LayerCandidate> layers)
    {
        foreach (var layer in layers)
        {
            if (!string.IsNullOrWhiteSpace(layer.ExternalSku))
            {
                return layer.ExternalSku;
            }
        }

        return null;
    }

    private static bool? CoalesceStock(ReadOnlySpan<LayerCandidate> layers)
    {
        foreach (var layer in layers)
        {
            if (layer.InStock.HasValue)
            {
                return layer.InStock;
            }
        }

        return null;
    }

    private static bool HasProfileSelectors(DomainParserProfileData? profile) =>
        profile is not null
        && (!string.IsNullOrWhiteSpace(profile.PriceSelector)
            || !string.IsNullOrWhiteSpace(profile.OldPriceSelector)
            || !string.IsNullOrWhiteSpace(profile.AvailabilitySelector)
            || !string.IsNullOrWhiteSpace(profile.TitleSelector)
            || !string.IsNullOrWhiteSpace(profile.SkuSelector));

    // Layer 1: domain_profile
    private static LayerCandidate ExtractDomainProfile(HtmlDocument doc, DomainParserProfileData profile)
    {
        var rawPrice = MiniCssSelector.EvaluateValue(doc, profile.PriceSelector, excludeOldPriceNodes: true);
        var price = PriceAndStockExtractor.ParsePrice(rawPrice);

        var rawOldPrice = MiniCssSelector.EvaluateValue(doc, profile.OldPriceSelector);
        var oldPrice = PriceAndStockExtractor.ParsePrice(rawOldPrice);

        var rawAvailability = MiniCssSelector.EvaluateValue(doc, profile.AvailabilitySelector);
        var inStock = PriceAndStockExtractor.ParseAvailability(rawAvailability, profile);

        var rawTitle = MiniCssSelector.EvaluateValue(doc, profile.TitleSelector);
        var title = PriceAndStockExtractor.CleanText(rawTitle);

        var rawSku = MiniCssSelector.EvaluateValue(doc, profile.SkuSelector);
        var sku = PriceAndStockExtractor.CleanSku(rawSku);

        var currency = PriceAndStockExtractor.NormalizeCurrency(null, rawPrice);

        return new LayerCandidate("domain_profile", title, sku, price, oldPrice, currency, inStock);
    }

    // Layer 2: json_ld
    private static LayerCandidate ExtractJsonLd(HtmlDocument doc, DomainParserProfileData? profile)
    {
        foreach (var el in doc.AllElements)
        {
            if (el.Tag != "script")
            {
                continue;
            }

            var typeAttr = el.GetAttribute("type");
            if (typeAttr is null || !typeAttr.Contains("ld+json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rawScript = el.GetRawInnerText();
            if (string.IsNullOrWhiteSpace(rawScript))
            {
                continue;
            }

            foreach (var jsonChunk in PrepareJsonLdChunks(rawScript))
            {
                try
                {
                    using var jsonDoc = JsonDocument.Parse(
                        jsonChunk,
                        new JsonDocumentOptions
                        {
                            AllowTrailingCommas = true,
                            CommentHandling = JsonCommentHandling.Skip,
                            MaxDepth = 64,
                        });

                    var found = FindProductOfferInJson(jsonDoc.RootElement, profile);
                    if (found is { Price: > 0m })
                    {
                        return found.Value;
                    }
                }
                catch (JsonException)
                {
                    // Continue scanning remaining ld+json blocks if one block is irreparably malformed.
                }
            }
        }

        return LayerCandidate.Empty;
    }

    private static IEnumerable<string> PrepareJsonLdChunks(string rawScript)
    {
        var cleaned = rawScript.Trim();
        if (cleaned.StartsWith("<!--", StringComparison.Ordinal))
        {
            cleaned = cleaned[4..];
        }

        if (cleaned.EndsWith("-->", StringComparison.Ordinal))
        {
            cleaned = cleaned[..^3];
        }

        if (cleaned.StartsWith("<![CDATA[", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[9..];
            if (cleaned.EndsWith("]]>", StringComparison.Ordinal))
            {
                cleaned = cleaned[..^3];
            }
        }

        cleaned = SanitizeJsonControlCharsAndTrailingCommas(cleaned.Trim());
        if (cleaned.Length > 0)
        {
            yield return cleaned;
        }
    }

    private static string SanitizeJsonControlCharsAndTrailingCommas(string json)
    {
        var sb = new StringBuilder(json.Length + 16);
        var inString = false;
        var escaped = false;

        foreach (var ch in json)
        {
            if (inString)
            {
                if (escaped)
                {
                    sb.Append(ch);
                    escaped = false;
                    continue;
                }

                if (ch == '\\')
                {
                    sb.Append(ch);
                    escaped = true;
                    continue;
                }

                if (ch == '"')
                {
                    sb.Append(ch);
                    inString = false;
                    continue;
                }

                if (ch == '\n')
                {
                    sb.Append("\\n");
                    continue;
                }

                if (ch == '\r')
                {
                    sb.Append("\\r");
                    continue;
                }

                if (ch == '\t')
                {
                    sb.Append("\\t");
                    continue;
                }

                if (char.IsControl(ch))
                {
                    continue;
                }

                sb.Append(ch);
            }
            else
            {
                if (ch == '"')
                {
                    inString = true;
                }

                sb.Append(ch);
            }
        }

        return TrailingCommaJsonRegex.Replace(sb.ToString(), "$1");
    }

    private static LayerCandidate? FindProductOfferInJson(JsonElement root, DomainParserProfileData? profile)
    {
        var productObjects = new List<JsonElement>();
        var standaloneOfferObjects = new List<JsonElement>();
        var queue = new Queue<JsonElement>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in current.EnumerateArray())
                {
                    queue.Enqueue(item);
                }

                continue;
            }

            if (current.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (HasSchemaType(current, ["Product", "ProductGroup", "IndividualProduct", "ProductModel", "SomeProducts"]))
            {
                productObjects.Add(current);
            }
            else if (HasSchemaType(current, ["Offer", "AggregateOffer"]))
            {
                standaloneOfferObjects.Add(current);
            }

            if (TryGetPropertyIgnoreCase(current, "@graph", out var graphEl))
            {
                queue.Enqueue(graphEl);
            }

            if (TryGetPropertyIgnoreCase(current, "mainEntity", out var mainEntityEl))
            {
                queue.Enqueue(mainEntityEl);
            }
        }

        foreach (var product in productObjects)
        {
            var candidate = ExtractFromJsonProduct(product, profile);
            if (candidate is { Price: > 0m })
            {
                return candidate;
            }
        }

        foreach (var offer in standaloneOfferObjects)
        {
            var offerDetails = ExtractFromJsonOffer(offer, profile);
            if (offerDetails.Price is > 0m)
            {
                return new LayerCandidate(
                    "json_ld",
                    offerDetails.Name,
                    offerDetails.Sku,
                    offerDetails.Price,
                    offerDetails.OldPrice,
                    offerDetails.Currency ?? "UAH",
                    offerDetails.InStock);
            }
        }

        return null;
    }

    private static LayerCandidate? ExtractFromJsonProduct(JsonElement product, DomainParserProfileData? profile)
    {
        var title = PriceAndStockExtractor.CleanText(GetJsonString(product, "name"));
        var sku = PriceAndStockExtractor.CleanSku(
            GetJsonString(product, "sku")
            ?? GetJsonString(product, "mpn")
            ?? GetJsonString(product, "gtin13")
            ?? GetJsonString(product, "gtin")
            ?? GetJsonString(product, "gtin12")
            ?? GetJsonString(product, "gtin14")
            ?? GetJsonString(product, "gtin8")
            ?? GetJsonString(product, "productID"));

        var offerNodes = new List<JsonElement>();
        if (TryGetPropertyIgnoreCase(product, "offers", out var offersProp))
        {
            CollectOfferElements(offersProp, offerNodes);
        }

        if (offerNodes.Count == 0 && TryGetPropertyIgnoreCase(product, "hasVariant", out var variantsProp))
        {
            foreach (var variant in EnumerateObjectOrArray(variantsProp))
            {
                if (TryGetPropertyIgnoreCase(variant, "offers", out var variantOffers))
                {
                    CollectOfferElements(variantOffers, offerNodes);
                }
            }
        }

        if (offerNodes.Count == 0)
        {
            // Some non-standard plugins place price directly on Product.
            var directPrice = ParseJsonDecimal(product, "price") ?? ParseJsonDecimal(product, "lowPrice");
            if (directPrice is > 0m)
            {
                var directOld = ParseJsonDecimal(product, "oldPrice") ?? ParseJsonDecimal(product, "highPrice");
                var directCurrency = PriceAndStockExtractor.NormalizeCurrency(GetJsonString(product, "priceCurrency"));
                var directStock = PriceAndStockExtractor.ParseAvailability(GetJsonString(product, "availability"), profile);
                return new LayerCandidate("json_ld", title, sku, directPrice, directOld, directCurrency, directStock);
            }

            return null;
        }

        JsonOfferExtracted? bestInStock = null;
        JsonOfferExtracted? bestAny = null;

        foreach (var offerNode in offerNodes)
        {
            var extracted = ExtractFromJsonOffer(offerNode, profile);
            if (extracted.Price is null or <= 0m)
            {
                continue;
            }

            if (bestAny is null || extracted.Price < bestAny.Value.Price)
            {
                bestAny = extracted;
            }

            if (extracted.InStock == true && (bestInStock is null || extracted.Price < bestInStock.Value.Price))
            {
                bestInStock = extracted;
            }
        }

        var chosen = bestInStock ?? bestAny;
        if (chosen is null)
        {
            return null;
        }

        return new LayerCandidate(
            "json_ld",
            title ?? chosen.Value.Name,
            sku ?? chosen.Value.Sku,
            chosen.Value.Price,
            chosen.Value.OldPrice,
            chosen.Value.Currency ?? "UAH",
            chosen.Value.InStock);
    }

    private static void CollectOfferElements(JsonElement element, List<JsonElement> target)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                CollectOfferElements(item, target);
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            target.Add(element);
            if (TryGetPropertyIgnoreCase(element, "offers", out var nestedOffers))
            {
                CollectOfferElements(nestedOffers, target);
            }
        }
    }

    private static JsonOfferExtracted ExtractFromJsonOffer(JsonElement offer, DomainParserProfileData? profile)
    {
        var price = ParseJsonDecimal(offer, "price");
        var lowPrice = ParseJsonDecimal(offer, "lowPrice");
        var highPrice = ParseJsonDecimal(offer, "highPrice");
        var explicitOld = ParseJsonDecimal(offer, "oldPrice")
            ?? ParseJsonDecimal(offer, "priceWithoutDiscount")
            ?? ParseJsonDecimal(offer, "listPrice");

        decimal? specSalePrice = null;
        decimal? specListPrice = null;
        string? specCurrency = null;

        if (TryGetPropertyIgnoreCase(offer, "priceSpecification", out var priceSpecEl))
        {
            foreach (var spec in EnumerateObjectOrArray(priceSpecEl))
            {
                var specPrice = ParseJsonDecimal(spec, "price") ?? ParseJsonDecimal(spec, "minPrice");
                specCurrency ??= GetJsonString(spec, "priceCurrency");
                var priceType = GetJsonString(spec, "priceType") ?? string.Empty;

                if (priceType.Contains("Strikethrough", StringComparison.OrdinalIgnoreCase)
                    || priceType.Contains("ListPrice", StringComparison.OrdinalIgnoreCase)
                    || priceType.Contains("SRP", StringComparison.OrdinalIgnoreCase)
                    || priceType.Contains("MSRP", StringComparison.OrdinalIgnoreCase))
                {
                    if (specPrice is > 0m && (specListPrice is null || specPrice > specListPrice))
                    {
                        specListPrice = specPrice;
                    }
                }
                else if (specPrice is > 0m && (specSalePrice is null || specPrice < specSalePrice))
                {
                    specSalePrice = specPrice;
                }
            }
        }

        var finalPrice = price ?? lowPrice ?? specSalePrice ?? highPrice;
        var finalOldPrice = specListPrice ?? explicitOld;

        if (finalOldPrice is null
            && finalPrice is > 0m
            && highPrice is > 0m
            && highPrice.Value > finalPrice.Value
            && (lowPrice.HasValue || price.HasValue || specSalePrice.HasValue))
        {
            finalOldPrice = highPrice;
        }

        var rawCurrency = GetJsonString(offer, "priceCurrency") ?? specCurrency;
        var rawPriceString = GetJsonString(offer, "price") ?? GetJsonString(offer, "lowPrice");
        var currency = PriceAndStockExtractor.NormalizeCurrency(rawCurrency, rawPriceString);

        var availabilityStr = GetJsonString(offer, "availability");
        var inStock = PriceAndStockExtractor.ParseAvailability(availabilityStr, profile);

        var offerSku = PriceAndStockExtractor.CleanSku(
            GetJsonString(offer, "sku")
            ?? GetJsonString(offer, "mpn")
            ?? GetJsonString(offer, "gtin13")
            ?? GetJsonString(offer, "gtin"));

        var offerName = PriceAndStockExtractor.CleanText(GetJsonString(offer, "name"));

        return new JsonOfferExtracted(offerName, offerSku, finalPrice, finalOldPrice, currency, inStock);
    }

    private static bool HasSchemaType(JsonElement obj, ReadOnlySpan<string> expectedTypes)
    {
        if (!TryGetPropertyIgnoreCase(obj, "@type", out var typeProp))
        {
            return false;
        }

        if (typeProp.ValueKind == JsonValueKind.String)
        {
            return MatchesSchemaTypeName(typeProp.GetString(), expectedTypes);
        }

        if (typeProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in typeProp.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && MatchesSchemaTypeName(item.GetString(), expectedTypes))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool MatchesSchemaTypeName(string? rawType, ReadOnlySpan<string> expectedTypes)
    {
        if (string.IsNullOrWhiteSpace(rawType))
        {
            return false;
        }

        var normalized = rawType.Trim();
        var slashIdx = normalized.LastIndexOf('/');
        if (slashIdx >= 0 && slashIdx < normalized.Length - 1)
        {
            normalized = normalized[(slashIdx + 1)..];
        }

        var colonIdx = normalized.LastIndexOf(':');
        if (colonIdx >= 0 && colonIdx < normalized.Length - 1)
        {
            normalized = normalized[(colonIdx + 1)..];
        }

        foreach (var expected in expectedTypes)
        {
            if (normalized.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<JsonElement> EnumerateObjectOrArray(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            yield return element;
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    yield return item;
                }
            }
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            if (obj.TryGetProperty(name, out value))
            {
                return true;
            }

            foreach (var prop in obj.EnumerateObject())
            {
                if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string? GetJsonString(JsonElement obj, string propertyName)
    {
        if (!TryGetPropertyIgnoreCase(obj, propertyName, out var el))
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Object => GetJsonString(el, "@id") ?? GetJsonString(el, "name") ?? GetJsonString(el, "value"),
            _ => null,
        };
    }

    private static decimal? ParseJsonDecimal(JsonElement obj, string propertyName)
    {
        if (!TryGetPropertyIgnoreCase(obj, propertyName, out var el))
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var d))
        {
            return PriceAndStockExtractor.NormalizePrice(d);
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            return PriceAndStockExtractor.ParsePrice(el.GetString());
        }

        return null;
    }

    // Layer 3: microdata
    private static LayerCandidate ExtractMicrodata(HtmlDocument doc, DomainParserProfileData? profile)
    {
        decimal? price = null;
        decimal? lowPrice = null;
        decimal? oldPrice = null;
        string? rawCurrency = null;
        string? rawPriceText = null;
        bool? inStock = null;
        string? title = null;
        string? h1Title = null;
        string? sku = null;

        // First check if there is an explicit schema.org/Product scope to prioritize over breadcrumbs/related cards.
        var productScope = FindPrimaryProductScope(doc);

        foreach (var el in doc.AllElements)
        {
            var itempropAttr = el.GetAttribute("itemprop");
            if (string.IsNullOrWhiteSpace(itempropAttr))
            {
                continue;
            }

            if (IsInsideIgnoredMicrodataScope(el, productScope))
            {
                continue;
            }

            var inPrimaryScope = productScope is null || IsDescendantOrSelf(el, productScope);
            var props = itempropAttr.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            foreach (var prop in props)
            {
                if (prop.Equals("price", StringComparison.OrdinalIgnoreCase))
                {
                    var val = ReadMicrodataValue(el, excludeOldPrice: true);
                    var parsed = PriceAndStockExtractor.ParsePrice(val);
                    if (parsed is > 0m && (price is null || inPrimaryScope))
                    {
                        if (price is null)
                        {
                            price = parsed;
                            rawPriceText = val;
                        }
                    }
                }
                else if (prop.Equals("lowPrice", StringComparison.OrdinalIgnoreCase))
                {
                    var val = ReadMicrodataValue(el, excludeOldPrice: true);
                    var parsed = PriceAndStockExtractor.ParsePrice(val);
                    if (parsed is > 0m && lowPrice is null)
                    {
                        lowPrice = parsed;
                        rawPriceText ??= val;
                    }
                }
                else if (prop.Equals("oldPrice", StringComparison.OrdinalIgnoreCase)
                    || prop.Equals("highPrice", StringComparison.OrdinalIgnoreCase))
                {
                    var val = ReadMicrodataValue(el, excludeOldPrice: false);
                    var parsed = PriceAndStockExtractor.ParsePrice(val);
                    if (parsed is > 0m && oldPrice is null)
                    {
                        oldPrice = parsed;
                    }
                }
                else if (prop.Equals("priceCurrency", StringComparison.OrdinalIgnoreCase))
                {
                    rawCurrency ??= ReadMicrodataValue(el, excludeOldPrice: false);
                }
                else if (prop.Equals("availability", StringComparison.OrdinalIgnoreCase))
                {
                    if (inStock is null)
                    {
                        var val = el.GetAttribute("content")
                            ?? el.GetAttribute("href")
                            ?? el.GetAttribute("value")
                            ?? el.GetInnerText();
                        inStock = PriceAndStockExtractor.ParseAvailability(val, profile);
                    }
                }
                else if (prop.Equals("name", StringComparison.OrdinalIgnoreCase))
                {
                    var val = PriceAndStockExtractor.CleanText(ReadMicrodataValue(el, excludeOldPrice: false));
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        if (el.Tag == "h1")
                        {
                            h1Title ??= val;
                        }
                        else if (inPrimaryScope)
                        {
                            title ??= val;
                        }
                    }
                }
                else if (prop.Equals("sku", StringComparison.OrdinalIgnoreCase)
                    || prop.Equals("mpn", StringComparison.OrdinalIgnoreCase)
                    || prop.Equals("gtin13", StringComparison.OrdinalIgnoreCase))
                {
                    if (sku is null && inPrimaryScope)
                    {
                        sku = PriceAndStockExtractor.CleanSku(ReadMicrodataValue(el, excludeOldPrice: false));
                    }
                }
            }
        }

        var finalPrice = price ?? lowPrice;
        if (finalPrice is null)
        {
            return new LayerCandidate("microdata", h1Title ?? title, sku, null, oldPrice, null, inStock);
        }

        var currency = PriceAndStockExtractor.NormalizeCurrency(rawCurrency, rawPriceText);
        return new LayerCandidate("microdata", h1Title ?? title, sku, finalPrice, oldPrice, currency, inStock);
    }

    private static HtmlElement? FindPrimaryProductScope(HtmlDocument doc)
    {
        foreach (var el in doc.AllElements)
        {
            var itemType = el.GetAttribute("itemtype");
            if (itemType is not null
                && (itemType.Contains("/Product", StringComparison.OrdinalIgnoreCase)
                    || itemType.Contains("/IndividualProduct", StringComparison.OrdinalIgnoreCase)))
            {
                return el;
            }
        }

        return null;
    }

    private static bool IsInsideIgnoredMicrodataScope(HtmlElement el, HtmlElement? primaryProductScope)
    {
        var curr = el.Parent;
        while (curr is not null && curr != primaryProductScope)
        {
            var itemType = curr.GetAttribute("itemtype");
            if (itemType is not null
                && (itemType.Contains("BreadcrumbList", StringComparison.OrdinalIgnoreCase)
                    || itemType.Contains("ListItem", StringComparison.OrdinalIgnoreCase)
                    || itemType.Contains("Review", StringComparison.OrdinalIgnoreCase)
                    || itemType.Contains("Organization", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            curr = curr.Parent;
        }

        return false;
    }

    private static bool IsDescendantOrSelf(HtmlElement node, HtmlElement ancestor)
    {
        HtmlElement? curr = node;
        while (curr is not null)
        {
            if (curr == ancestor)
            {
                return true;
            }

            curr = curr.Parent;
        }

        return false;
    }

    private static string? ReadMicrodataValue(HtmlElement el, bool excludeOldPrice)
    {
        if (el.GetAttribute("content") is { Length: > 0 } content)
        {
            return content;
        }

        if (el.Tag is "data" or "input" or "meter" && el.GetAttribute("value") is { Length: > 0 } value)
        {
            return value;
        }

        var text = el.GetInnerText(excludeOldPrice);
        if (!string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        return el.GetAttribute("href");
    }

    // Layer 4: opengraph
    private static LayerCandidate ExtractOpenGraph(HtmlDocument doc, DomainParserProfileData? profile)
    {
        decimal? basePrice = null;
        decimal? salePrice = null;
        decimal? explicitOldPrice = null;
        string? rawCurrency = null;
        string? rawPriceText = null;
        bool? inStock = null;
        string? title = null;
        string? sku = null;

        foreach (var el in doc.AllElements)
        {
            if (el.Tag != "meta")
            {
                continue;
            }

            var key = (el.GetAttribute("property") ?? el.GetAttribute("name"))?.Trim().ToLowerInvariant();
            var content = el.GetAttribute("content");
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(content))
            {
                continue;
            }

            switch (key)
            {
                case "product:price:amount":
                case "og:price:amount":
                    basePrice ??= PriceAndStockExtractor.ParsePrice(content);
                    rawPriceText ??= content;
                    break;
                case "product:sale_price:amount":
                case "og:sale_price:amount":
                    salePrice ??= PriceAndStockExtractor.ParsePrice(content);
                    rawPriceText ??= content;
                    break;
                case "product:original_price:amount":
                case "product:regular_price:amount":
                    explicitOldPrice ??= PriceAndStockExtractor.ParsePrice(content);
                    break;
                case "product:price:currency":
                case "og:price:currency":
                case "product:sale_price:currency":
                    rawCurrency ??= content;
                    break;
                case "product:availability":
                case "og:availability":
                    inStock ??= PriceAndStockExtractor.ParseAvailability(content, profile);
                    break;
                case "og:title":
                case "twitter:title":
                    title ??= PriceAndStockExtractor.CleanText(content);
                    break;
                case "product:retailer_item_id":
                case "product:mfr_part_no":
                    sku ??= PriceAndStockExtractor.CleanSku(content);
                    break;
            }
        }

        decimal? finalPrice;
        decimal? finalOldPrice = explicitOldPrice;

        if (salePrice is > 0m && basePrice is > 0m && basePrice.Value > salePrice.Value)
        {
            finalPrice = salePrice;
            finalOldPrice ??= basePrice;
        }
        else
        {
            finalPrice = salePrice ?? basePrice;
        }

        var currency = PriceAndStockExtractor.NormalizeCurrency(rawCurrency, rawPriceText);
        return new LayerCandidate("opengraph", title, sku, finalPrice, finalOldPrice, currency, inStock);
    }

    // Layer 5: heuristic
    private static LayerCandidate ExtractHeuristic(HtmlDocument doc, DomainParserProfileData? profile)
    {
        decimal? price = null;
        decimal? oldPrice = null;
        string? rawPriceText = null;

        // 1. Check Prom.ua data-qaprice attribute if present on [data-qaid="product_price"].
        var promPriceEl = MiniCssSelector.QueryFirst(doc, "[data-qaid=\"product_price\"]");
        if (promPriceEl is not null)
        {
            var qaPrice = promPriceEl.GetAttribute("data-qaprice");
            price = PriceAndStockExtractor.ParsePrice(qaPrice)
                ?? PriceAndStockExtractor.ParsePrice(promPriceEl.GetInnerText(excludeOldPriceNodes: true));
            rawPriceText = promPriceEl.GetInnerText(excludeOldPriceNodes: true);
        }

        // 2. Standard Ukrainian & CMS price selectors.
        if (price is null)
        {
            foreach (var selector in HeuristicPriceSelectors)
            {
                foreach (var el in MiniCssSelector.QueryAll(doc, selector))
                {
                    if (HtmlElement.IsOldPriceElement(el))
                    {
                        continue;
                    }

                    // Capture any child crossed-out price before stripping it from current price text.
                    if (oldPrice is null)
                    {
                        oldPrice = ExtractChildOldPrice(el);
                    }

                    var text = el.GetInnerText(excludeOldPriceNodes: true);
                    var candidatePrice = PriceAndStockExtractor.ParsePrice(text);
                    if (candidatePrice is > 0m)
                    {
                        price = candidatePrice;
                        rawPriceText = text;
                        break;
                    }
                }

                if (price is > 0m)
                {
                    break;
                }
            }
        }

        // 3. Standalone <ins> + <del> pair anywhere on the page (WooCommerce / custom themes).
        if (price is null)
        {
            foreach (var ins in doc.AllElements)
            {
                if (ins.Tag != "ins")
                {
                    continue;
                }

                var text = ins.GetInnerText(excludeOldPriceNodes: true);
                var insPrice = PriceAndStockExtractor.ParsePrice(text);
                if (insPrice is > 0m)
                {
                    price = insPrice;
                    rawPriceText = text;
                    break;
                }
            }
        }

        // 4. Last-resort currency-anchored scan ("1 299,50 грн" / "1 299 ₴").
        if (price is null)
        {
            var bodyEl = MiniCssSelector.QueryFirst(doc, "main")
                ?? MiniCssSelector.QueryFirst(doc, "body")
                ?? doc.Root;
            var bodyText = bodyEl.GetInnerText(excludeOldPriceNodes: true);
            price = PriceAndStockExtractor.ParsePrice(bodyText, preferCurrencyAnchored: true);
            rawPriceText ??= bodyText;
        }

        // Old price extraction from dedicated old-price selectors.
        if (oldPrice is null)
        {
            foreach (var selector in HeuristicOldPriceSelectors)
            {
                var rawOld = MiniCssSelector.EvaluateValue(doc, selector);
                var parsedOld = PriceAndStockExtractor.ParsePrice(rawOld);
                if (parsedOld is > 0m && (price is null || parsedOld > price))
                {
                    oldPrice = parsedOld;
                    break;
                }
            }
        }

        var meta = ExtractMetadataFallbacks(doc, profile);
        var currency = PriceAndStockExtractor.NormalizeCurrency(null, rawPriceText);

        return new LayerCandidate(
            "heuristic",
            meta.Title,
            meta.ExternalSku,
            price,
            oldPrice,
            currency,
            meta.InStock);
    }

    private static decimal? ExtractChildOldPrice(HtmlElement container)
    {
        foreach (var child in container.Descendants())
        {
            if (HtmlElement.IsOldPriceElement(child))
            {
                var parsed = PriceAndStockExtractor.ParsePrice(child.GetInnerText());
                if (parsed is > 0m)
                {
                    return parsed;
                }
            }
        }

        return null;
    }

    private static LayerCandidate ExtractMetadataFallbacks(HtmlDocument doc, DomainParserProfileData? profile)
    {
        var title = PriceAndStockExtractor.CleanText(
            MiniCssSelector.EvaluateValue(doc, "[data-qaid=\"product_name\"]")
            ?? MiniCssSelector.EvaluateValue(doc, "h1")
            ?? MiniCssSelector.EvaluateValue(doc, "title"));

        string? sku = null;
        foreach (var skuSelector in HeuristicSkuSelectors)
        {
            sku = PriceAndStockExtractor.CleanSku(MiniCssSelector.EvaluateValue(doc, skuSelector));
            if (!string.IsNullOrWhiteSpace(sku))
            {
                break;
            }
        }

        if (sku is null)
        {
            var bodyText = (MiniCssSelector.QueryFirst(doc, "main")
                ?? MiniCssSelector.QueryFirst(doc, "body")
                ?? doc.Root).GetInnerText();
            var match = HeuristicSkuLabelRegex.Match(bodyText);
            if (match.Success)
            {
                sku = PriceAndStockExtractor.CleanSku(match.Groups[1].Value);
            }
        }

        bool? inStock = null;
        foreach (var availSelector in HeuristicAvailabilitySelectors)
        {
            foreach (var el in MiniCssSelector.QueryAll(doc, availSelector))
            {
                inStock = PriceAndStockExtractor.ParseAvailability(el.GetInnerText(), profile);
                if (inStock.HasValue)
                {
                    break;
                }
            }

            if (inStock.HasValue)
            {
                break;
            }
        }

        if (!inStock.HasValue)
        {
            var mainText = (MiniCssSelector.QueryFirst(doc, "main")
                ?? MiniCssSelector.QueryFirst(doc, "body")
                ?? doc.Root).GetInnerText();
            inStock = PriceAndStockExtractor.ParseAvailability(mainText, profile);
        }

        return new LayerCandidate("heuristic", title, sku, null, null, null, inStock);
    }

    private readonly record struct JsonOfferExtracted(
        string? Name,
        string? Sku,
        decimal? Price,
        decimal? OldPrice,
        string? Currency,
        bool? InStock);

    private readonly record struct LayerCandidate(
        string Method,
        string? Title,
        string? ExternalSku,
        decimal? Price,
        decimal? OldPrice,
        string? Currency,
        bool? InStock)
    {
        public static LayerCandidate Empty => new(string.Empty, null, null, null, null, null, null);
    }
}
