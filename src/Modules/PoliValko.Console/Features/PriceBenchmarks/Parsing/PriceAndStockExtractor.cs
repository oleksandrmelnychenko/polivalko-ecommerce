using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PoliValko.Console.Features.PriceBenchmarks.Parsing;

internal static class PriceAndStockExtractor
{
    public const string AntiBotErrorCode = "anti_bot_challenge";
    public const string AntiBotErrorMessage =
        "Сайт захищений антибот-перевіркою (CAPTCHA/Cloudflare) — вкажіть ціну вручну або використайте прайс-лист (XML/YML)";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex CurrencyAnchoredPriceRegex = new(
        @"(?:(?:₴|грн\.?|uah|usd|eur|\$|€)\s*)?(?<!\d)(\d{1,3}(?:[\s\u00A0\u202F\u2007\u2009']\d{3})+(?:[.,]\d{1,2})?|\d+(?:[.,]\d{1,2})?)(?!\d)\s*(?:грн\.?|₴|uah|usd|eur|\$|€)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex StandaloneNumberRegex = new(
        @"(?<![\d/])(\d{1,3}(?:[\s\u00A0\u202F\u2007\u2009',.]\d{3})+(?:[.,]\d{1,4})?|\d+(?:[.,]\d{1,4})?)(?![\d/])",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex SkuPrefixRegex = new(
        @"^\s*(?:артикул|арт\.?|код\s+товару|код\s+товара|код|sku|id|модель)\s*[:#№\-]?\s*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly string[] DefaultOutOfStockPhrases =
    [
        "немає в наявності",
        "нема в наявності",
        "не в наявності",
        "немає на складі",
        "товар закінчився",
        "закінчився",
        "розпродано",
        "відсутній на складі",
        "відсутній",
        "під замовлення",
        "очікується поставка",
        "очікується",
        "знято з виробництва",
        "архівний товар",
        "тимчасово недоступний",
        "недоступний",
        "нет в наличии",
        "товар закончился",
        "закончился",
        "распродано",
        "под заказ",
        "снят с производства",
        "out of stock",
        "out_of_stock",
        "outofstock",
        "sold out",
        "soldout",
        "discontinued",
        "backorder",
        "back_order",
        "preorder",
        "pre_order",
        "pre-order",
        "presale",
        "unavailable",
        "not available",
    ];

    private static readonly string[] DefaultInStockPhrases =
    [
        "є в наявності",
        "в наявності",
        "у наявності",
        "готовий до відправки",
        "готово до відправки",
        "готовий до відправлення",
        "є на складі",
        "на складі",
        "закінчується",
        "в наличии",
        "есть в наличии",
        "готов к отправке",
        "in stock",
        "in_stock",
        "instock",
        "instoreonly",
        "onlineonly",
        "limitedavailability",
        "limited_availability",
        "limited availability",
    ];

    private static readonly string[] ChallengeMarkers =
    [
        "cf-turnstile",
        "challenges.cloudflare.com/turnstile",
        "/cdn-cgi/challenge-platform/",
        "cf-browser-verification",
        "_cf_chl_opt",
        "cf_chl_opt",
        "jschl-answer",
        "g-recaptcha",
        "google.com/recaptcha",
        "recaptcha/enterprise.js",
        "h-captcha",
        "hcaptcha.com/1/api.js",
        "attention required! | cloudflare",
        "just a moment...",
        "ddos-guard",
    ];

    public static string? ExtractDomain(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        var host = uri.DnsSafeHost.TrimEnd('.').ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal) && host.Length > 4 && host.IndexOf('.', 4) > 4)
        {
            host = host[4..];
        }

        return string.IsNullOrEmpty(host) ? null : host;
    }

    public static string? ResolveUrl(string? candidateUrl, string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(candidateUrl))
        {
            return null;
        }

        var raw = WebUtility.HtmlDecode(candidateUrl).Trim();
        if (raw.Length == 0
            || raw.StartsWith('#')
            || raw.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (raw.StartsWith("//", StringComparison.Ordinal))
        {
            var scheme = Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseForScheme)
                && baseForScheme.Scheme is "http" or "https"
                ? baseForScheme.Scheme
                : "https";
            raw = $"{scheme}:{raw}";
        }

        if (!raw.StartsWith('/') && Uri.TryCreate(raw, UriKind.Absolute, out var absolute))
        {
            return absolute.Scheme is "http" or "https" ? absolute.AbsoluteUri : null;
        }

        if (!string.IsNullOrWhiteSpace(baseUrl)
            && Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var baseUri)
            && baseUri.Scheme is "http" or "https"
            && Uri.TryCreate(baseUri, raw, out var resolved))
        {
            return resolved.Scheme is "http" or "https" ? resolved.AbsoluteUri : null;
        }

        return null;
    }

    public static decimal? ParsePrice(string? raw, bool preferCurrencyAnchored = false)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var decoded = WebUtility.HtmlDecode(raw).Trim();
        if (decoded.Length == 0)
        {
            return null;
        }

        if (preferCurrencyAnchored)
        {
            var anchored = CurrencyAnchoredPriceRegex.Match(decoded);
            if (anchored.Success && TryParseNumericToken(anchored.Groups[1].Value, out var anchoredValue))
            {
                return NormalizePrice(anchoredValue);
            }
        }

        var currencyMatch = CurrencyAnchoredPriceRegex.Match(decoded);
        if (currencyMatch.Success && TryParseNumericToken(currencyMatch.Groups[1].Value, out var currencyValue))
        {
            return NormalizePrice(currencyValue);
        }

        if (preferCurrencyAnchored)
        {
            return null;
        }

        var match = StandaloneNumberRegex.Match(decoded);
        if (match.Success && TryParseNumericToken(match.Groups[1].Value, out var value))
        {
            return NormalizePrice(value);
        }

        return null;
    }

    public static decimal? NormalizePrice(decimal? value)
    {
        if (value is null || value.Value <= 0m || value.Value > 100_000_000m)
        {
            return null;
        }

        var rounded = decimal.Round(value.Value, 2, MidpointRounding.AwayFromZero);
        return rounded > 0m ? rounded : null;
    }

    public static decimal? NormalizeOldPrice(decimal? oldPrice, decimal? currentPrice)
    {
        var normalizedOld = NormalizePrice(oldPrice);
        var normalizedCurrent = NormalizePrice(currentPrice);
        if (normalizedOld is null || normalizedCurrent is null)
        {
            return null;
        }

        return normalizedOld.Value > normalizedCurrent.Value ? normalizedOld : null;
    }

    public static string NormalizeCurrency(string? rawCurrency, string? rawPriceText = null)
    {
        var probe = $"{rawCurrency} {rawPriceText}".Trim();
        if (probe.Length == 0)
        {
            return "UAH";
        }

        if (probe.Contains("₴", StringComparison.Ordinal)
            || probe.Contains("грн", StringComparison.OrdinalIgnoreCase)
            || probe.Contains("uah", StringComparison.OrdinalIgnoreCase)
            || probe.Contains("980", StringComparison.Ordinal))
        {
            return "UAH";
        }

        if (probe.Contains("usd", StringComparison.OrdinalIgnoreCase) || probe.Contains('$'))
        {
            return "USD";
        }

        if (probe.Contains("eur", StringComparison.OrdinalIgnoreCase) || probe.Contains('€'))
        {
            return "EUR";
        }

        if (probe.Contains("pln", StringComparison.OrdinalIgnoreCase)
            || probe.Contains("zł", StringComparison.OrdinalIgnoreCase))
        {
            return "PLN";
        }

        if (!string.IsNullOrWhiteSpace(rawCurrency))
        {
            var trimmed = rawCurrency.Trim().ToUpperInvariant();
            if (trimmed.Length == 3 && trimmed.All(char.IsAsciiLetter))
            {
                return trimmed;
            }
        }

        return "UAH";
    }

    public static bool? ParseAvailability(string? raw, DomainParserProfileData? profile = null)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var text = CollapseWhitespace(WebUtility.HtmlDecode(raw));
        if (text.Length == 0)
        {
            return null;
        }

        var lower = text.ToLowerInvariant();

        // 1. Custom profile out-of-stock patterns first (prevents "Немає в наявності" matching "в наявності").
        if (MatchesCustomPattern(text, lower, profile?.OutOfStockPatterns))
        {
            return false;
        }

        // 2. Built-in negative phrases before positive phrases so "немає в наявності" never triggers "в наявності".
        foreach (var phrase in DefaultOutOfStockPhrases)
        {
            if (ContainsBoundedOrSubstring(lower, phrase))
            {
                return false;
            }
        }

        // 3. Custom profile in-stock patterns.
        if (MatchesCustomPattern(text, lower, profile?.InStockPatterns))
        {
            return true;
        }

        // 4. Exact boolean/schema tokens.
        if (lower is "true" or "1" or "yes" or "y" or "available")
        {
            return true;
        }

        if (lower is "false" or "0" or "no" or "n")
        {
            return false;
        }

        // 5. Built-in positive phrases.
        foreach (var phrase in DefaultInStockPhrases)
        {
            if (ContainsBoundedOrSubstring(lower, phrase))
            {
                return true;
            }
        }

        // Handle schema.org URL tails such as https://schema.org/InStock
        if (lower.Contains("schema.org/", StringComparison.Ordinal))
        {
            if (lower.EndsWith("/instock", StringComparison.Ordinal)
                || lower.EndsWith("/instoreonly", StringComparison.Ordinal)
                || lower.EndsWith("/onlineonly", StringComparison.Ordinal)
                || lower.EndsWith("/limitedavailability", StringComparison.Ordinal))
            {
                return true;
            }

            if (lower.EndsWith("/outofstock", StringComparison.Ordinal)
                || lower.EndsWith("/soldout", StringComparison.Ordinal)
                || lower.EndsWith("/discontinued", StringComparison.Ordinal)
                || lower.EndsWith("/preorder", StringComparison.Ordinal)
                || lower.EndsWith("/backorder", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return null;
    }

    public static bool ContainsAntiBotChallengeMarkers(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return false;
        }

        foreach (var marker in ChallengeMarkers)
        {
            if (html.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool ContainsStructuredProductSignals(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return false;
        }

        return html.Contains("application/ld+json", StringComparison.OrdinalIgnoreCase)
            || html.Contains("itemprop=\"price\"", StringComparison.OrdinalIgnoreCase)
            || html.Contains("itemprop='price'", StringComparison.OrdinalIgnoreCase)
            || html.Contains("itemprop=\"lowPrice\"", StringComparison.OrdinalIgnoreCase)
            || html.Contains("product:price:amount", StringComparison.OrdinalIgnoreCase)
            || html.Contains("og:price:amount", StringComparison.OrdinalIgnoreCase)
            || html.Contains("<yml_catalog", StringComparison.OrdinalIgnoreCase)
            || html.Contains("<g:price", StringComparison.OrdinalIgnoreCase);
    }

    public static string? CleanText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var cleaned = CollapseWhitespace(WebUtility.HtmlDecode(raw));
        return cleaned.Length == 0 ? null : cleaned;
    }

    public static string? CleanSku(string? raw)
    {
        var cleaned = CleanText(raw);
        if (cleaned is null)
        {
            return null;
        }

        cleaned = SkuPrefixRegex.Replace(cleaned, string.Empty).Trim();
        return cleaned.Length is > 0 and <= 128 ? cleaned : null;
    }

    public static string CollapseWhitespace(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length);
        var prevSpace = true;
        foreach (var ch in input)
        {
            if (char.IsWhiteSpace(ch) || ch is '\u00A0' or '\u202F' or '\u2007' or '\u2009' or '\u200B')
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }

        if (sb.Length > 0 && sb[^1] == ' ')
        {
            sb.Length--;
        }

        return sb.ToString();
    }

    private static bool TryParseNumericToken(string rawToken, out decimal result)
    {
        result = 0m;
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return false;
        }

        // Remove spaces, non-breaking spaces, and apostrophe thousands separators.
        var sb = new StringBuilder(rawToken.Length);
        foreach (var ch in rawToken)
        {
            if (char.IsWhiteSpace(ch) || ch is '\u00A0' or '\u202F' or '\u2007' or '\u2009' or '\'')
            {
                continue;
            }

            sb.Append(ch);
        }

        var cleaned = sb.ToString().TrimEnd('.', ',');
        if (cleaned.Length == 0)
        {
            return false;
        }

        var lastDot = cleaned.LastIndexOf('.');
        var lastComma = cleaned.LastIndexOf(',');

        if (lastDot >= 0 && lastComma >= 0)
        {
            if (lastComma > lastDot)
            {
                // 1.299,50 -> 1299.50
                cleaned = cleaned.Replace(".", string.Empty, StringComparison.Ordinal)
                    .Replace(',', '.');
            }
            else
            {
                // 1,299.50 -> 1299.50
                cleaned = cleaned.Replace(",", string.Empty, StringComparison.Ordinal);
            }
        }
        else if (lastComma >= 0)
        {
            var commaCount = cleaned.Count(c => c == ',');
            var digitsAfter = cleaned.Length - lastComma - 1;
            if (commaCount > 1 || (digitsAfter == 3 && lastComma <= 3 && cleaned[0] != '0'))
            {
                // 1,299 or 12,345,678 -> thousands separator
                cleaned = cleaned.Replace(",", string.Empty, StringComparison.Ordinal);
            }
            else
            {
                // 1299,50 or 24,5 -> decimal separator
                cleaned = cleaned.Replace(',', '.');
            }
        }
        else if (lastDot >= 0)
        {
            var dotCount = cleaned.Count(c => c == '.');
            if (dotCount > 1)
            {
                // 1.299.000 -> thousands separator
                cleaned = cleaned.Replace(".", string.Empty, StringComparison.Ordinal);
            }
        }

        return decimal.TryParse(
            cleaned,
            NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out result);
    }

    private static bool MatchesCustomPattern(string original, string lower, string? patternSpec)
    {
        if (string.IsNullOrWhiteSpace(patternSpec))
        {
            return false;
        }

        var trimmed = patternSpec.Trim();
        if (trimmed.StartsWith("regex:", StringComparison.OrdinalIgnoreCase))
        {
            var regexBody = trimmed[6..].Trim();
            if (regexBody.Length == 0)
            {
                return false;
            }

            try
            {
                return Regex.IsMatch(original, regexBody, RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeout);
            }
            catch (Exception ex) when (ex is RegexParseException or RegexMatchTimeoutException)
            {
                return false;
            }
        }

        var parts = trimmed.Split(['|', ';', ',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            if (part.Length == 0)
            {
                continue;
            }

            var partLower = part.ToLowerInvariant();
            var idx = lower.IndexOf(partLower, StringComparison.Ordinal);
            if (idx >= 0)
            {
                // Guard against "немає в наявності" matching custom positive pattern "в наявності".
                var prefix = idx > 0 ? lower[Math.Max(0, idx - 8)..idx] : string.Empty;
                if (!partLower.Contains("нема", StringComparison.Ordinal)
                    && !partLower.Contains("нет", StringComparison.Ordinal)
                    && (prefix.EndsWith("немає ", StringComparison.Ordinal)
                        || prefix.EndsWith("нема ", StringComparison.Ordinal)
                        || prefix.EndsWith("не ", StringComparison.Ordinal)
                        || prefix.EndsWith("нет ", StringComparison.Ordinal)))
                {
                    continue;
                }

                return true;
            }
        }

        return false;
    }

    private static bool ContainsBoundedOrSubstring(string lowerText, string phrase)
    {
        if (phrase.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or ' '))
        {
            var idx = lowerText.IndexOf(phrase, StringComparison.Ordinal);
            while (idx >= 0)
            {
                var startOk = idx == 0 || !char.IsAsciiLetterOrDigit(lowerText[idx - 1]);
                var endIdx = idx + phrase.Length;
                var endOk = endIdx >= lowerText.Length || !char.IsAsciiLetterOrDigit(lowerText[endIdx]);
                if (startOk && endOk)
                {
                    return true;
                }

                idx = lowerText.IndexOf(phrase, idx + 1, StringComparison.Ordinal);
            }

            return false;
        }

        return lowerText.Contains(phrase, StringComparison.Ordinal);
    }
}
