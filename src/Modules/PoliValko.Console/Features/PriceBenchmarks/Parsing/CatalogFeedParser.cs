using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PoliValko.Console.Features.PriceBenchmarks.Parsing;

public sealed class CatalogFeedParser
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex BareAmpersandXmlRegex = new(
        @"&(?!(?:[a-zA-Z][a-zA-Z0-9]*|#\d+|#x[0-9a-fA-F]+);)",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly string[] HeuristicCardSelectors =
    [
        "[data-qaid=\"product_block\"]",
        ".catalog-grid__cell",
        ".goods-tile",
        ".products-layout__item",
        ".catalogCard",
        ".product-layout",
        ".product-thumb",
        "li.product",
        ".product-card",
        ".product-item",
        ".catalog-item",
        ".goods-item",
        "article.product",
        "[itemtype*=\"schema.org/Product\"]",
    ];

    private static readonly string[] CardTitleSelectors =
    [
        "[data-qaid=\"product_name\"]",
        ".goods-tile__title",
        ".catalogCard-title",
        ".product-card__title",
        ".product-item__title",
        ".product-title",
        ".product-name",
        "h2",
        "h3",
        "h4",
        "[class*=\"title\"]",
        "[class*=\"name\"]",
    ];

    private static readonly string[] CardPriceSelectors =
    [
        "[data-qaid=\"product_price\"]",
        ".goods-tile__price-value",
        ".catalogCard-price",
        ".product-price__item",
        ".price-new",
        ".price ins",
        ".product-card__price",
        ".current-price",
        ".product-price",
        ".price",
        "[class*=\"price\"]",
    ];

    private static readonly string[] CardOldPriceSelectors =
    [
        "[data-qaid=\"old_price\"]",
        "[data-qaid=\"price_without_discount\"]",
        ".goods-tile__price--old",
        ".catalogCard-oldPrice",
        ".product-price__old",
        ".price-old",
        ".old-price",
        "del",
        "s",
    ];

    public IReadOnlyList<ParsedCatalogItemData> ParseContent(
        string content,
        string baseUrl,
        DomainParserProfileData? profile = null)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        var trimmed = content.TrimStart('\uFEFF').Trim();
        if (trimmed.Length == 0)
        {
            return [];
        }

        var safeBaseUrl = baseUrl?.Trim() ?? string.Empty;

        // 1. XML feeds: Prom.ua / Rozetka YML or Google Merchant RSS / Atom
        if (LooksLikeXmlFeed(trimmed))
        {
            var xmlItems = TryParseXmlFeed(trimmed, safeBaseUrl, profile);
            if (xmlItems.Count > 0)
            {
                return xmlItems;
            }
        }

        // 2. CSV / TSV pasted text (when not HTML/XML markup)
        if (!LooksLikeHtmlOrXmlMarkup(trimmed))
        {
            var csvItems = ParseCsvOrTsv(trimmed, safeBaseUrl, profile);
            if (csvItems.Count > 0)
            {
                return csvItems;
            }
        }

        // 3. HTML category / listing page
        return ParseHtmlCatalog(trimmed, safeBaseUrl, profile);
    }

    private static bool LooksLikeXmlFeed(string trimmed)
    {
        if (trimmed.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return trimmed.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<!DOCTYPE yml_catalog", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<yml_catalog", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<rss", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<feed", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<shop", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<offers", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeHtmlOrXmlMarkup(string trimmed) =>
        trimmed.StartsWith('<')
        || trimmed.Contains("<div", StringComparison.OrdinalIgnoreCase)
        || trimmed.Contains("<article", StringComparison.OrdinalIgnoreCase)
        || trimmed.Contains("<a ", StringComparison.OrdinalIgnoreCase)
        || trimmed.Contains("<html", StringComparison.OrdinalIgnoreCase)
        || trimmed.Contains("<table", StringComparison.OrdinalIgnoreCase)
        || trimmed.Contains("<ul", StringComparison.OrdinalIgnoreCase);

    private static List<ParsedCatalogItemData> TryParseXmlFeed(
        string xmlContent,
        string baseUrl,
        DomainParserProfileData? profile)
    {
        var doc = TryLoadSafeXDocument(xmlContent)
            ?? TryLoadSafeXDocument(BareAmpersandXmlRegex.Replace(xmlContent, "&amp;"));
        if (doc?.Root is null)
        {
            return [];
        }

        // Check for YML <offer> elements first.
        var ymlOffers = doc.Descendants()
            .Where(e => e.Name.LocalName.Equals("offer", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (ymlOffers.Count > 0)
        {
            return ParseYmlOffers(ymlOffers, baseUrl, profile);
        }

        // Check for Google Merchant RSS <item> or Atom <entry> elements.
        var merchantEntries = doc.Descendants()
            .Where(e => e.Name.LocalName.Equals("item", StringComparison.OrdinalIgnoreCase)
                || e.Name.LocalName.Equals("entry", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (merchantEntries.Count > 0)
        {
            return ParseGoogleMerchantEntries(merchantEntries, baseUrl, profile);
        }

        return [];
    }

    private static XDocument? TryLoadSafeXDocument(string xml)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                CheckCharacters = false,
                MaxCharactersFromEntities = 1024 * 1024,
            };

            using var stringReader = new StringReader(xml);
            using var xmlReader = XmlReader.Create(stringReader, settings);
            return XDocument.Load(xmlReader, LoadOptions.None);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    // 1A. Prom.ua / Rozetka YML XML
    private static List<ParsedCatalogItemData> ParseYmlOffers(
        List<XElement> offers,
        string baseUrl,
        DomainParserProfileData? profile)
    {
        var results = new List<ParsedCatalogItemData>(offers.Count);

        foreach (var offer in offers)
        {
            var offerId = GetXmlAttributeIgnoreCase(offer, "id")?.Trim();
            var rawUrl = GetChildValue(offer, "url");
            var resolvedUrl = PriceAndStockExtractor.ResolveUrl(rawUrl, baseUrl)
                ?? (!string.IsNullOrWhiteSpace(baseUrl) && !string.IsNullOrWhiteSpace(offerId)
                    ? $"{baseUrl.TrimEnd('/')}#offer-{offerId}"
                    : string.Empty);

            var name = PriceAndStockExtractor.CleanText(
                GetChildValue(offer, "name_ua")
                ?? GetChildValue(offer, "name")
                ?? BuildVendorModelTitle(offer));

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(resolvedUrl))
            {
                continue;
            }

            var price = PriceAndStockExtractor.ParsePrice(GetChildValue(offer, "price"));
            var rawOldPrice = PriceAndStockExtractor.ParsePrice(
                GetChildValue(offer, "oldprice")
                ?? GetChildValue(offer, "price_old")
                ?? GetChildValue(offer, "price_promo_old"));
            var oldPrice = PriceAndStockExtractor.NormalizeOldPrice(rawOldPrice, price);

            var sku = PriceAndStockExtractor.CleanSku(
                GetChildValue(offer, "vendorCode")
                ?? GetChildValue(offer, "article")
                ?? GetChildValue(offer, "code")
                ?? offerId);

            var barcode = PriceAndStockExtractor.CleanText(GetChildValue(offer, "barcode"));
            var imageUrl = PriceAndStockExtractor.ResolveUrl(
                GetChildValue(offer, "picture") ?? GetChildValue(offer, "image"),
                baseUrl);

            var inStock = ParseYmlAvailability(offer, profile);

            results.Add(new ParsedCatalogItemData(
                Url: resolvedUrl,
                Title: name,
                ExternalSku: sku,
                Barcode: barcode,
                Price: price,
                OldPrice: oldPrice,
                InStock: inStock,
                ImageUrl: imageUrl));
        }

        return results;
    }

    private static string? BuildVendorModelTitle(XElement offer)
    {
        var typePrefix = PriceAndStockExtractor.CleanText(GetChildValue(offer, "typePrefix"));
        var vendor = PriceAndStockExtractor.CleanText(GetChildValue(offer, "vendor"));
        var model = PriceAndStockExtractor.CleanText(GetChildValue(offer, "model") ?? GetChildValue(offer, "title"));

        if (model is null && typePrefix is null)
        {
            return null;
        }

        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(typePrefix))
        {
            parts.Add(typePrefix);
        }

        if (!string.IsNullOrWhiteSpace(vendor)
            && (model is null || !model.Contains(vendor, StringComparison.OrdinalIgnoreCase)))
        {
            parts.Add(vendor);
        }

        if (!string.IsNullOrWhiteSpace(model))
        {
            parts.Add(model);
        }

        return parts.Count > 0 ? string.Join(' ', parts) : null;
    }

    private static bool? ParseYmlAvailability(XElement offer, DomainParserProfileData? profile)
    {
        var availAttr = GetXmlAttributeIgnoreCase(offer, "available");
        if (!string.IsNullOrWhiteSpace(availAttr))
        {
            var parsed = PriceAndStockExtractor.ParseAvailability(availAttr, profile);
            if (parsed.HasValue)
            {
                return parsed.Value;
            }
        }

        var stockQtyStr = GetChildValue(offer, "stock_quantity") ?? GetChildValue(offer, "quantity_in_stock");
        if (!string.IsNullOrWhiteSpace(stockQtyStr) && decimal.TryParse(stockQtyStr.Trim(), out var qty))
        {
            return qty > 0m;
        }

        var presence = GetChildValue(offer, "available") ?? GetChildValue(offer, "presence_sure");
        if (!string.IsNullOrWhiteSpace(presence))
        {
            var parsed = PriceAndStockExtractor.ParseAvailability(presence, profile);
            if (parsed.HasValue)
            {
                return parsed.Value;
            }
        }

        // Per YML specification, omitted available attribute defaults to true.
        return true;
    }

    // 1B. Google Merchant RSS / Atom XML
    private static List<ParsedCatalogItemData> ParseGoogleMerchantEntries(
        List<XElement> entries,
        string baseUrl,
        DomainParserProfileData? profile)
    {
        var results = new List<ParsedCatalogItemData>(entries.Count);

        foreach (var entry in entries)
        {
            var title = PriceAndStockExtractor.CleanText(
                GetMerchantValue(entry, "title") ?? GetChildValue(entry, "title"));

            var rawLink = ExtractMerchantLink(entry);
            var resolvedUrl = PriceAndStockExtractor.ResolveUrl(rawLink, baseUrl);

            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(resolvedUrl))
            {
                continue;
            }

            var basePrice = PriceAndStockExtractor.ParsePrice(GetMerchantValue(entry, "price"));
            var salePrice = PriceAndStockExtractor.ParsePrice(GetMerchantValue(entry, "sale_price"));

            decimal? finalPrice;
            decimal? finalOldPrice = null;

            if (salePrice is > 0m && basePrice is > 0m && basePrice.Value > salePrice.Value)
            {
                finalPrice = salePrice;
                finalOldPrice = basePrice;
            }
            else
            {
                finalPrice = salePrice ?? basePrice;
            }

            finalOldPrice = PriceAndStockExtractor.NormalizeOldPrice(finalOldPrice, finalPrice);

            var availabilityRaw = GetMerchantValue(entry, "availability");
            var inStock = PriceAndStockExtractor.ParseAvailability(availabilityRaw, profile);

            var mpn = PriceAndStockExtractor.CleanSku(GetMerchantValue(entry, "mpn"));
            var gId = PriceAndStockExtractor.CleanSku(GetMerchantValue(entry, "id"));
            var sku = mpn ?? gId;

            var barcode = PriceAndStockExtractor.CleanText(
                GetMerchantValue(entry, "gtin") ?? GetMerchantValue(entry, "barcode") ?? GetMerchantValue(entry, "ean"));

            var imageUrl = PriceAndStockExtractor.ResolveUrl(
                GetMerchantValue(entry, "image_link") ?? GetMerchantValue(entry, "image"),
                baseUrl);

            results.Add(new ParsedCatalogItemData(
                Url: resolvedUrl,
                Title: title,
                ExternalSku: sku,
                Barcode: barcode,
                Price: finalPrice,
                OldPrice: finalOldPrice,
                InStock: inStock,
                ImageUrl: imageUrl));
        }

        return results;
    }

    private static string? ExtractMerchantLink(XElement entry)
    {
        // Prefer g:link or <link> text, then Atom <link href="..." />.
        foreach (var child in entry.Elements())
        {
            if (!child.Name.LocalName.Equals("link", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(child.Value))
            {
                return child.Value.Trim();
            }

            var rel = GetXmlAttributeIgnoreCase(child, "rel");
            var href = GetXmlAttributeIgnoreCase(child, "href");
            if (!string.IsNullOrWhiteSpace(href)
                && (string.IsNullOrWhiteSpace(rel) || rel.Equals("alternate", StringComparison.OrdinalIgnoreCase)))
            {
                return href.Trim();
            }
        }

        return GetMerchantValue(entry, "mobile_link");
    }

    private static string? GetMerchantValue(XElement parent, string localName)
    {
        XElement? fallback = null;
        foreach (var child in parent.Elements())
        {
            if (!child.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(child.Name.NamespaceName)
                && child.Name.NamespaceName.Contains("google.com", StringComparison.OrdinalIgnoreCase))
            {
                return child.Value;
            }

            fallback ??= child;
        }

        return fallback?.Value;
    }

    private static string? GetChildValue(XElement parent, string localName)
    {
        foreach (var child in parent.Elements())
        {
            if (child.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(child.Value))
            {
                return child.Value;
            }
        }

        return null;
    }

    private static string? GetXmlAttributeIgnoreCase(XElement element, string attrName)
    {
        foreach (var attr in element.Attributes())
        {
            if (attr.Name.LocalName.Equals(attrName, StringComparison.OrdinalIgnoreCase))
            {
                return attr.Value;
            }
        }

        return null;
    }

    // 2. CSV / TSV Pasted Text
    private static List<ParsedCatalogItemData> ParseCsvOrTsv(
        string content,
        string baseUrl,
        DomainParserProfileData? profile)
    {
        var lines = content
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        if (lines.Count == 0)
        {
            return [];
        }

        var delimiter = DetectCsvDelimiter(lines);
        var rows = lines
            .Select(line => SplitDelimitedLine(line, delimiter))
            .Where(cols => cols.Count >= 2)
            .ToList();

        if (rows.Count == 0)
        {
            return [];
        }

        var mapping = DetectCsvColumnMapping(rows, out var startRowIndex);
        if (mapping.TitleIndex < 0 && mapping.UrlIndex < 0)
        {
            return [];
        }

        var results = new List<ParsedCatalogItemData>();
        for (var r = startRowIndex; r < rows.Count; r++)
        {
            var cols = rows[r];
            var rawUrl = GetColumn(cols, mapping.UrlIndex);
            var resolvedUrl = PriceAndStockExtractor.ResolveUrl(rawUrl, baseUrl);
            var title = PriceAndStockExtractor.CleanText(GetColumn(cols, mapping.TitleIndex));
            var price = PriceAndStockExtractor.ParsePrice(GetColumn(cols, mapping.PriceIndex));
            var oldPrice = PriceAndStockExtractor.NormalizeOldPrice(
                PriceAndStockExtractor.ParsePrice(GetColumn(cols, mapping.OldPriceIndex)),
                price);
            var sku = PriceAndStockExtractor.CleanSku(GetColumn(cols, mapping.SkuIndex));
            var barcode = PriceAndStockExtractor.CleanText(GetColumn(cols, mapping.BarcodeIndex));
            var inStock = PriceAndStockExtractor.ParseAvailability(GetColumn(cols, mapping.StockIndex), profile);
            var imageUrl = PriceAndStockExtractor.ResolveUrl(GetColumn(cols, mapping.ImageIndex), baseUrl);

            if (string.IsNullOrWhiteSpace(title) || (string.IsNullOrWhiteSpace(resolvedUrl) && price is null))
            {
                continue;
            }

            resolvedUrl ??= baseUrl;
            if (string.IsNullOrWhiteSpace(resolvedUrl))
            {
                continue;
            }

            results.Add(new ParsedCatalogItemData(
                Url: resolvedUrl,
                Title: title,
                ExternalSku: sku,
                Barcode: barcode,
                Price: price,
                OldPrice: oldPrice,
                InStock: inStock,
                ImageUrl: imageUrl));
        }

        return results;
    }

    private static char DetectCsvDelimiter(List<string> lines)
    {
        var sampleCount = Math.Min(lines.Count, 10);
        ReadOnlySpan<char> candidates = ['\t', ';', ','];

        foreach (var delim in candidates)
        {
            var counts = new List<int>(sampleCount);
            for (var i = 0; i < sampleCount; i++)
            {
                counts.Add(CountUnquotedChar(lines[i], delim));
            }

            if (counts[0] >= 1 && counts.All(c => c == counts[0]))
            {
                return delim;
            }
        }

        var first = lines[0];
        if (CountUnquotedChar(first, '\t') >= 1)
        {
            return '\t';
        }

        if (CountUnquotedChar(first, ';') >= 1)
        {
            return ';';
        }

        return ',';
    }

    private static int CountUnquotedChar(string line, char target)
    {
        var count = 0;
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes && ch == target)
            {
                count++;
            }
        }

        return count;
    }

    private static List<string> SplitDelimitedLine(string line, char delimiter)
    {
        var cols = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        sb.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    sb.Append(ch);
                }
            }
            else
            {
                if (ch == '"' && sb.Length == 0)
                {
                    inQuotes = true;
                }
                else if (ch == delimiter)
                {
                    cols.Add(sb.ToString().Trim());
                    sb.Clear();
                }
                else
                {
                    sb.Append(ch);
                }
            }
        }

        cols.Add(sb.ToString().Trim());
        return cols;
    }

    private static CsvColumnMapping DetectCsvColumnMapping(List<List<string>> rows, out int startRowIndex)
    {
        var header = rows[0];
        int urlIdx = -1, titleIdx = -1, priceIdx = -1, oldPriceIdx = -1, skuIdx = -1, barcodeIdx = -1, stockIdx = -1, imgIdx = -1;

        for (var i = 0; i < header.Count; i++)
        {
            var h = header[i].Trim().Trim('"').ToLowerInvariant();
            switch (h)
            {
                case "url" or "link" or "href" or "product_url" or "посилання" or "адреса":
                    if (urlIdx < 0)
                    {
                        urlIdx = i;
                    }

                    break;
                case "title" or "name" or "product" or "product_name" or "model" or "назва" or "найменування" or "товар":
                    if (titleIdx < 0)
                    {
                        titleIdx = i;
                    }

                    break;
                case "price" or "sale_price" or "current_price" or "ціна" or "цена" or "акційна ціна":
                    if (priceIdx < 0)
                    {
                        priceIdx = i;
                    }

                    break;
                case "old_price" or "oldprice" or "regular_price" or "стара ціна" or "старая цена":
                    if (oldPriceIdx < 0)
                    {
                        oldPriceIdx = i;
                    }

                    break;
                case "sku" or "vendorcode" or "vendor_code" or "article" or "mpn" or "code" or "артикул" or "код" or "код товару":
                    if (skuIdx < 0)
                    {
                        skuIdx = i;
                    }

                    break;
                case "barcode" or "gtin" or "ean" or "штрихкод":
                    if (barcodeIdx < 0)
                    {
                        barcodeIdx = i;
                    }

                    break;
                case "stock" or "in_stock" or "availability" or "available" or "наявність" or "наличие":
                    if (stockIdx < 0)
                    {
                        stockIdx = i;
                    }

                    break;
                case "image" or "image_url" or "picture" or "image_link" or "фото" or "зображення":
                    if (imgIdx < 0)
                    {
                        imgIdx = i;
                    }

                    break;
            }
        }

        if (titleIdx >= 0 || (urlIdx >= 0 && priceIdx >= 0))
        {
            startRowIndex = 1;
            return new CsvColumnMapping(urlIdx, titleIdx, priceIdx, oldPriceIdx, skuIdx, barcodeIdx, stockIdx, imgIdx);
        }

        // Headerless inference from first data row.
        startRowIndex = 0;
        var sample = rows[0];
        for (var i = 0; i < sample.Count; i++)
        {
            var val = sample[i];
            if (urlIdx < 0 && (val.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || val.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || val.StartsWith('/')))
            {
                urlIdx = i;
                continue;
            }

            if (priceIdx < 0
                && PriceAndStockExtractor.ParsePrice(val) is > 0m
                && !val.Any(c => char.IsLetter(c) && !"грнuah₴usdeur".Contains(char.ToLowerInvariant(c), StringComparison.Ordinal)))
            {
                priceIdx = i;
                continue;
            }
        }

        var longestTextLen = 0;
        for (var i = 0; i < sample.Count; i++)
        {
            if (i == urlIdx || i == priceIdx)
            {
                continue;
            }

            if (sample[i].Length > longestTextLen)
            {
                longestTextLen = sample[i].Length;
                titleIdx = i;
            }
        }

        return new CsvColumnMapping(urlIdx, titleIdx, priceIdx, oldPriceIdx, skuIdx, barcodeIdx, stockIdx, imgIdx);
    }

    private static string? GetColumn(List<string> cols, int index) =>
        index >= 0 && index < cols.Count ? cols[index] : null;

    // 3. HTML Category / Listing Page
    private static List<ParsedCatalogItemData> ParseHtmlCatalog(
        string html,
        string baseUrl,
        DomainParserProfileData? profile)
    {
        var doc = HtmlMiniDom.Parse(html);
        List<HtmlElement> cardElements;

        if (!string.IsNullOrWhiteSpace(profile?.CatalogItemSelector))
        {
            cardElements = MiniCssSelector.QueryAll(doc, profile.CatalogItemSelector);
        }
        else
        {
            cardElements = FindHeuristicCatalogCards(doc);
        }

        if (cardElements.Count == 0)
        {
            return [];
        }

        var itemsByUrl = new Dictionary<string, ParsedCatalogItemData>(StringComparer.OrdinalIgnoreCase);
        var orderedUrls = new List<string>(cardElements.Count);

        foreach (var card in cardElements)
        {
            var item = ExtractCardItem(doc, card, baseUrl, profile);
            if (item is null)
            {
                continue;
            }

            if (!itemsByUrl.TryGetValue(item.Url, out var existing))
            {
                itemsByUrl[item.Url] = item;
                orderedUrls.Add(item.Url);
            }
            else
            {
                // Merge richer fields if duplicate card link encountered.
                itemsByUrl[item.Url] = MergeCatalogItem(existing, item);
            }
        }

        return orderedUrls.Select(u => itemsByUrl[u]).ToList();
    }

    private static List<HtmlElement> FindHeuristicCatalogCards(HtmlDocument doc)
    {
        foreach (var selector in HeuristicCardSelectors)
        {
            var matches = MiniCssSelector.QueryAll(doc, selector);
            if (matches.Count > 0)
            {
                return matches;
            }
        }

        // Generic innermost product card discovery: containers with <a href> + UAH/price text.
        var candidateContainers = new List<HtmlElement>();
        foreach (var el in doc.AllElements)
        {
            if (el.Tag is not ("div" or "li" or "article" or "tr"))
            {
                continue;
            }

            if (!HasNavigableProductLink(el))
            {
                continue;
            }

            var text = el.GetInnerText(excludeOldPriceNodes: true);
            if (text.Length is < 8 or > 1500)
            {
                continue;
            }

            if (PriceAndStockExtractor.ParsePrice(text, preferCurrencyAnchored: true) is > 0m)
            {
                candidateContainers.Add(el);
            }
        }

        if (candidateContainers.Count == 0)
        {
            return [];
        }

        var candidateSet = new HashSet<HtmlElement>(candidateContainers);
        return candidateContainers
            .Where(el => !el.Descendants().Any(d => candidateSet.Contains(d)))
            .ToList();
    }

    private static bool HasNavigableProductLink(HtmlElement container)
    {
        foreach (var child in container.Descendants())
        {
            if (child.Tag == "a" && child.GetAttribute("href") is { Length: > 0 } href)
            {
                var trimmed = href.Trim();
                if (!trimmed.StartsWith('#')
                    && !trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
                    && !trimmed.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)
                    && !trimmed.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static ParsedCatalogItemData? ExtractCardItem(
        HtmlDocument doc,
        HtmlElement card,
        string baseUrl,
        DomainParserProfileData? profile)
    {
        // 1. URL
        string? rawUrl = null;
        HtmlElement? primaryLinkElement = null;

        if (!string.IsNullOrWhiteSpace(profile?.CatalogLinkSelector))
        {
            var (_, attrSuffix) = MiniCssSelector.SplitAttributeSuffix(profile.CatalogLinkSelector);
            if (attrSuffix is not null)
            {
                rawUrl = MiniCssSelector.EvaluateValue(doc, profile.CatalogLinkSelector, scope: card);
            }
            else
            {
                var linkNode = MiniCssSelector.QueryFirst(doc, profile.CatalogLinkSelector, scope: card);
                if (linkNode is not null)
                {
                    primaryLinkElement = linkNode.Tag == "a"
                        ? linkNode
                        : linkNode.Descendants().FirstOrDefault(d => d.Tag == "a");
                    rawUrl = primaryLinkElement?.GetAttribute("href") ?? linkNode.GetAttribute("href");
                }
            }
        }

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            primaryLinkElement = PickBestCardAnchor(card);
            rawUrl = primaryLinkElement?.GetAttribute("href")
                ?? (card.Tag == "a" ? card.GetAttribute("href") : null);
        }

        var resolvedUrl = PriceAndStockExtractor.ResolveUrl(rawUrl, baseUrl);
        if (string.IsNullOrWhiteSpace(resolvedUrl))
        {
            return null;
        }

        // 2. Title
        string? title = null;
        if (!string.IsNullOrWhiteSpace(profile?.CatalogTitleSelector))
        {
            title = PriceAndStockExtractor.CleanText(
                MiniCssSelector.EvaluateValue(doc, profile.CatalogTitleSelector, scope: card));
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            foreach (var titleSelector in CardTitleSelectors)
            {
                var candidate = PriceAndStockExtractor.CleanText(
                    MiniCssSelector.EvaluateValue(doc, titleSelector, scope: card));
                if (!string.IsNullOrWhiteSpace(candidate) && candidate.Length >= 3)
                {
                    title = candidate;
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(title) && primaryLinkElement is not null)
        {
            title = PriceAndStockExtractor.CleanText(primaryLinkElement.GetInnerText())
                ?? PriceAndStockExtractor.CleanText(primaryLinkElement.GetAttribute("title"));
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            var img = card.Descendants().FirstOrDefault(d => d.Tag == "img");
            title = PriceAndStockExtractor.CleanText(img?.GetAttribute("alt"));
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        // 3. Price & OldPrice
        decimal? price = null;
        decimal? oldPrice = null;

        var priceSelector = profile?.CatalogPriceSelector ?? profile?.PriceSelector;
        if (!string.IsNullOrWhiteSpace(priceSelector))
        {
            price = PriceAndStockExtractor.ParsePrice(
                MiniCssSelector.EvaluateValue(doc, priceSelector, scope: card, excludeOldPriceNodes: true));
        }

        if (!string.IsNullOrWhiteSpace(profile?.OldPriceSelector))
        {
            oldPrice = PriceAndStockExtractor.ParsePrice(
                MiniCssSelector.EvaluateValue(doc, profile.OldPriceSelector, scope: card));
        }

        if (price is null)
        {
            var promPrice = MiniCssSelector.QueryFirst(doc, "[data-qaid=\"product_price\"]", scope: card);
            if (promPrice is not null)
            {
                price = PriceAndStockExtractor.ParsePrice(promPrice.GetAttribute("data-qaprice"))
                    ?? PriceAndStockExtractor.ParsePrice(promPrice.GetInnerText(excludeOldPriceNodes: true));
            }
        }

        if (price is null)
        {
            foreach (var selector in CardPriceSelectors)
            {
                foreach (var el in MiniCssSelector.QueryAll(doc, selector, scope: card))
                {
                    if (HtmlElement.IsOldPriceElement(el))
                    {
                        continue;
                    }

                    var candidatePrice = PriceAndStockExtractor.ParsePrice(el.GetInnerText(excludeOldPriceNodes: true));
                    if (candidatePrice is > 0m)
                    {
                        price = candidatePrice;
                        break;
                    }
                }

                if (price is > 0m)
                {
                    break;
                }
            }
        }

        if (price is null)
        {
            price = PriceAndStockExtractor.ParsePrice(
                card.GetInnerText(excludeOldPriceNodes: true),
                preferCurrencyAnchored: true);
        }

        if (oldPrice is null)
        {
            foreach (var selector in CardOldPriceSelectors)
            {
                var parsedOld = PriceAndStockExtractor.ParsePrice(
                    MiniCssSelector.EvaluateValue(doc, selector, scope: card));
                if (parsedOld is > 0m && (price is null || parsedOld > price))
                {
                    oldPrice = parsedOld;
                    break;
                }
            }
        }

        oldPrice = PriceAndStockExtractor.NormalizeOldPrice(oldPrice, price);

        // In generic heuristic mode, skip random navigation links that have no price and no explicit item selector.
        if (price is null && string.IsNullOrWhiteSpace(profile?.CatalogItemSelector))
        {
            return null;
        }

        // 4. SKU
        string? sku = null;
        if (!string.IsNullOrWhiteSpace(profile?.SkuSelector))
        {
            sku = PriceAndStockExtractor.CleanSku(
                MiniCssSelector.EvaluateValue(doc, profile.SkuSelector, scope: card));
        }

        sku ??= PriceAndStockExtractor.CleanSku(
            card.GetAttribute("data-sku")
            ?? card.GetAttribute("data-product-sku")
            ?? card.GetAttribute("data-vendor-code")
            ?? MiniCssSelector.EvaluateValue(doc, "[data-qaid=\"product_code\"], .product-code, .sku", scope: card));

        // 5. Availability
        bool? inStock = null;
        if (!string.IsNullOrWhiteSpace(profile?.AvailabilitySelector))
        {
            inStock = PriceAndStockExtractor.ParseAvailability(
                MiniCssSelector.EvaluateValue(doc, profile.AvailabilitySelector, scope: card),
                profile);
        }

        inStock ??= PriceAndStockExtractor.ParseAvailability(card.GetInnerText(), profile);

        // 6. Image
        string? imageUrl = null;
        foreach (var el in card.Descendants())
        {
            if (el.Tag != "img")
            {
                continue;
            }

            var src = el.GetAttribute("data-src")
                ?? el.GetAttribute("data-lazy")
                ?? el.GetAttribute("data-original")
                ?? el.GetAttribute("src");
            var resolvedImg = PriceAndStockExtractor.ResolveUrl(src, baseUrl);
            if (!string.IsNullOrWhiteSpace(resolvedImg))
            {
                imageUrl = resolvedImg;
                break;
            }
        }

        return new ParsedCatalogItemData(
            Url: resolvedUrl,
            Title: title,
            ExternalSku: sku,
            Barcode: null,
            Price: price,
            OldPrice: oldPrice,
            InStock: inStock,
            ImageUrl: imageUrl);
    }

    private static HtmlElement? PickBestCardAnchor(HtmlElement card)
    {
        HtmlElement? firstValid = null;
        HtmlElement? bestWithText = null;
        var bestLen = 0;

        foreach (var el in card.Descendants())
        {
            if (el.Tag != "a")
            {
                continue;
            }

            var href = el.GetAttribute("href");
            if (string.IsNullOrWhiteSpace(href))
            {
                continue;
            }

            var trimmed = href.Trim();
            if (trimmed.StartsWith('#')
                || trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            firstValid ??= el;
            var text = el.GetInnerText();
            if (text.Length > bestLen && !PriceTextOnly(text))
            {
                bestLen = text.Length;
                bestWithText = el;
            }
        }

        return bestWithText ?? firstValid;
    }

    private static bool PriceTextOnly(string text) =>
        text.Length < 20
        && (text.Contains("грн", StringComparison.OrdinalIgnoreCase) || text.Contains('₴'))
        && text.Count(char.IsDigit) > 0;

    private static ParsedCatalogItemData MergeCatalogItem(ParsedCatalogItemData a, ParsedCatalogItemData b) =>
        new(
            Url: a.Url,
            Title: b.Title.Length > a.Title.Length ? b.Title : a.Title,
            ExternalSku: a.ExternalSku ?? b.ExternalSku,
            Barcode: a.Barcode ?? b.Barcode,
            Price: a.Price ?? b.Price,
            OldPrice: a.OldPrice ?? b.OldPrice,
            InStock: a.InStock ?? b.InStock,
            ImageUrl: a.ImageUrl ?? b.ImageUrl);

    private readonly record struct CsvColumnMapping(
        int UrlIndex,
        int TitleIndex,
        int PriceIndex,
        int OldPriceIndex,
        int SkuIndex,
        int BarcodeIndex,
        int StockIndex,
        int ImageIndex);
}
