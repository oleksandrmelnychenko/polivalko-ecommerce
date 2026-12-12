using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace PoliValko.Console.Features.PriceBenchmarks.Parsing;

public sealed class SafePriceHttpFetcher : IDisposable
{
    public const int MaxRedirects = 5;
    public const int MaxResponseBytes = 4 * 1024 * 1024;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private static readonly Regex MetaCharsetRegex = new(
        @"<meta[^>]+charset\s*=\s*[""']?\s*([a-zA-Z0-9_\-]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex XmlEncodingRegex = new(
        @"<\?xml[^>]+encoding\s*=\s*[""']([a-zA-Z0-9_\-]+)[""']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private readonly HttpClient _httpClient;
    private readonly bool _disposeClient;
    private readonly Func<string, CancellationToken, ValueTask<IPAddress[]>> _dnsResolver;
    private readonly TimeSpan _timeout;
    private readonly int _maxResponseBytes;

    static SafePriceHttpFetcher()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public SafePriceHttpFetcher()
        : this(
            handler: null,
            dnsResolver: null,
            timeout: null,
            maxResponseBytes: MaxResponseBytes,
            disposeHandler: true)
    {
    }

    public SafePriceHttpFetcher(
        HttpMessageHandler? handler,
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver = null,
        TimeSpan? timeout = null,
        int maxResponseBytes = MaxResponseBytes,
        bool disposeHandler = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxResponseBytes);

        _dnsResolver = dnsResolver ?? DefaultDnsResolverAsync;
        _timeout = timeout ?? DefaultTimeout;
        _maxResponseBytes = maxResponseBytes;

        if (handler is null)
        {
            var socketsHandler = CreateSafeSocketsHandler(_dnsResolver);
            _httpClient = new HttpClient(socketsHandler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            _disposeClient = true;
        }
        else
        {
            _httpClient = new HttpClient(handler, disposeHandler: disposeHandler)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            _disposeClient = true;
        }
    }

    public static bool IsAllowedUrl(string? url, out Uri? validatedUri, out string? error)
    {
        validatedUri = null;
        error = null;

        if (string.IsNullOrWhiteSpace(url))
        {
            error = "Не вказано посилання.";
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            error = "Некоректна адреса сторінки.";
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            error = "Дозволені лише посилання http:// або https://.";
            return false;
        }

        if (uri.Port is not (80 or 443))
        {
            error = "Дозволені лише стандартні порти HTTP (80) або HTTPS (443).";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "Посилання з обліковими даними в адресі заборонено.";
            return false;
        }

        if (!IsAllowedHost(uri.DnsSafeHost, out error))
        {
            return false;
        }

        validatedUri = uri;
        return true;
    }

    public static bool IsAllowedHost(string? host, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(host))
        {
            error = "В адресі відсутній домен сайту.";
            return false;
        }

        var normalized = host.Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        if (normalized.Length == 0)
        {
            error = "В адресі відсутній домен сайту.";
            return false;
        }

        if (normalized is "localhost" or "local" or "internal" or "localdomain" or "broadcasthost"
            || normalized.EndsWith(".localhost", StringComparison.Ordinal)
            || normalized.EndsWith(".local", StringComparison.Ordinal)
            || normalized.EndsWith(".internal", StringComparison.Ordinal)
            || normalized.EndsWith(".localdomain", StringComparison.Ordinal)
            || normalized.EndsWith(".home.arpa", StringComparison.Ordinal))
        {
            error = "Доступ до локальних і внутрішніх адрес заборонено з міркувань безпеки.";
            return false;
        }

        if (IPAddress.TryParse(normalized, out var literalIp))
        {
            if (!IsAllowedIpAddress(literalIp))
            {
                error = "Доступ до приватних і локальних адрес заборонено з міркувань безпеки.";
                return false;
            }

            return true;
        }

        // Reject single-label intranet hostnames without a dot (e.g., http://postgres/ or http://redis:6379/).
        if (!normalized.Contains('.', StringComparison.Ordinal))
        {
            error = "Доступ до локальних і внутрішніх адрес заборонено з міркувань безпеки.";
            return false;
        }

        return true;
    }

    public static bool IsAllowedIpAddress(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            if (!address.TryWriteBytes(b, out _))
            {
                return false;
            }

            // 0.0.0.0/8 ("this" network, includes 0.0.0.0)
            if (b[0] == 0)
            {
                return false;
            }

            // 10.0.0.0/8 (private RFC 1918)
            if (b[0] == 10)
            {
                return false;
            }

            // 100.64.0.0/10 (CGNAT / Shared Address Space RFC 6598)
            if (b[0] == 100 && (b[1] & 0xC0) == 64)
            {
                return false;
            }

            // 127.0.0.0/8 (loopback)
            if (b[0] == 127)
            {
                return false;
            }

            // 169.254.0.0/16 (link-local + cloud metadata)
            if (b[0] == 169 && b[1] == 254)
            {
                return false;
            }

            // 172.16.0.0/12 (private RFC 1918: 172.16.0.0 - 172.31.255.255)
            if (b[0] == 172 && (b[1] & 0xF0) == 16)
            {
                return false;
            }

            // 192.0.0.0/24 (IETF protocol assignments)
            if (b[0] == 192 && b[1] == 0 && b[2] == 0)
            {
                return false;
            }

            // 192.168.0.0/16 (private RFC 1918)
            if (b[0] == 192 && b[1] == 168)
            {
                return false;
            }

            // 198.18.0.0/15 (benchmarking)
            if (b[0] == 198 && (b[1] == 18 || b[1] == 19))
            {
                return false;
            }

            // 224.0.0.0/4 (multicast 224-239) and 240.0.0.0/4 (reserved + 255.255.255.255 broadcast)
            if (b[0] >= 224)
            {
                return false;
            }

            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6None))
            {
                return false;
            }

            if (address.IsIPv4MappedToIPv6)
            {
                return IsAllowedIpAddress(address.MapToIPv4());
            }

            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
            {
                return false;
            }

            Span<byte> b = stackalloc byte[16];
            if (!address.TryWriteBytes(b, out _))
            {
                return false;
            }

            // Unspecified :: or loopback ::1 or IPv4-compatible ::a.b.c.d
            var first12Zero = true;
            for (var i = 0; i < 12; i++)
            {
                if (b[i] != 0)
                {
                    first12Zero = false;
                    break;
                }
            }

            if (first12Zero)
            {
                if (b[12] == 0 && b[13] == 0 && b[14] == 0 && b[15] <= 1)
                {
                    return false;
                }

                return IsAllowedIpAddress(new IPAddress(b.Slice(12, 4)));
            }

            // fc00::/7 Unique Local Addresses (fc00:: - fdff::)
            if ((b[0] & 0xFE) == 0xFC)
            {
                return false;
            }

            // fe80::/10 Link-Local
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)
            {
                return false;
            }

            // fec0::/10 Site-Local (deprecated)
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0xC0)
            {
                return false;
            }

            // ff00::/8 Multicast
            if (b[0] == 0xFF)
            {
                return false;
            }

            // 2002::/16 (6to4) - check embedded IPv4 in bytes[2..6]
            if (b[0] == 0x20 && b[1] == 0x02)
            {
                return IsAllowedIpAddress(new IPAddress(b.Slice(2, 4)));
            }

            // 64:ff9b::/96 (NAT64 well-known prefix) - check embedded IPv4 in bytes[12..16]
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B
                && b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0
                && b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0)
            {
                return IsAllowedIpAddress(new IPAddress(b.Slice(12, 4)));
            }

            // 2001:0000::/32 (Teredo) - obfuscated client IPv4 in last 4 bytes XOR 0xFF
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00)
            {
                Span<byte> teredoIpv4 =
                [
                    (byte)(b[12] ^ 0xFF),
                    (byte)(b[13] ^ 0xFF),
                    (byte)(b[14] ^ 0xFF),
                    (byte)(b[15] ^ 0xFF),
                ];
                return IsAllowedIpAddress(new IPAddress(teredoIpv4));
            }

            // 2001:db8::/32 (documentation) is safe for tests, keep allowed.
            return true;
        }

        return false;
    }

    public async Task<PriceFetchResult> FetchContentAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!IsAllowedUrl(url, out var currentUri, out var validationError) || currentUri is null)
        {
            return new PriceFetchResult(
                Success: false,
                FinalUrl: url ?? string.Empty,
                Domain: PriceAndStockExtractor.ExtractDomain(url),
                StatusCode: null,
                Content: null,
                ContentType: null,
                IsAntiBotBlocked: false,
                ErrorCode: "invalid_or_blocked_url",
                Error: validationError ?? "Некоректна адреса сторінки.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);
        var ct = timeoutCts.Token;

        try
        {
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                var dnsCheckError = await ValidateHostResolutionAsync(currentUri, ct).ConfigureAwait(false);
                if (dnsCheckError is not null)
                {
                    return new PriceFetchResult(
                        Success: false,
                        FinalUrl: currentUri.AbsoluteUri,
                        Domain: PriceAndStockExtractor.ExtractDomain(currentUri.AbsoluteUri),
                        StatusCode: null,
                        Content: null,
                        ContentType: null,
                        IsAntiBotBlocked: false,
                        ErrorCode: "ssrf_blocked",
                        Error: dnsCheckError);
                }

                using var request = CreateBrowserRequest(currentUri);
                using var response = await _httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);

                var statusCode = (int)response.StatusCode;

                if (IsRedirectStatusCode(response.StatusCode))
                {
                    var location = response.Headers.Location;
                    if (location is null)
                    {
                        return new PriceFetchResult(
                            Success: false,
                            FinalUrl: currentUri.AbsoluteUri,
                            Domain: PriceAndStockExtractor.ExtractDomain(currentUri.AbsoluteUri),
                            StatusCode: statusCode,
                            Content: null,
                            ContentType: null,
                            IsAntiBotBlocked: false,
                            ErrorCode: "invalid_redirect",
                            Error: "Сайт повернув некоректне перенаправлення.");
                    }

                    if (hop == MaxRedirects)
                    {
                        return new PriceFetchResult(
                            Success: false,
                            FinalUrl: currentUri.AbsoluteUri,
                            Domain: PriceAndStockExtractor.ExtractDomain(currentUri.AbsoluteUri),
                            StatusCode: statusCode,
                            Content: null,
                            ContentType: null,
                            IsAntiBotBlocked: false,
                            ErrorCode: "too_many_redirects",
                            Error: $"Перевищено ліміт перенаправлень (максимум {MaxRedirects}).");
                    }

                    var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                    if (!IsAllowedUrl(nextUri.AbsoluteUri, out var validatedNextUri, out var redirectUrlError)
                        || validatedNextUri is null)
                    {
                        return new PriceFetchResult(
                            Success: false,
                            FinalUrl: nextUri.AbsoluteUri,
                            Domain: PriceAndStockExtractor.ExtractDomain(nextUri.AbsoluteUri),
                            StatusCode: statusCode,
                            Content: null,
                            ContentType: null,
                            IsAntiBotBlocked: false,
                            ErrorCode: "ssrf_redirect_blocked",
                            Error: redirectUrlError ?? "Перенаправлення на заборонену адресу заблоковано з міркувань безпеки.");
                    }

                    currentUri = validatedNextUri;
                    continue;
                }

                var declaredLength = response.Content.Headers.ContentLength;
                if (declaredLength.HasValue && declaredLength.Value > _maxResponseBytes)
                {
                    return new PriceFetchResult(
                        Success: false,
                        FinalUrl: currentUri.AbsoluteUri,
                        Domain: PriceAndStockExtractor.ExtractDomain(currentUri.AbsoluteUri),
                        StatusCode: statusCode,
                        Content: null,
                        ContentType: response.Content.Headers.ContentType?.MediaType,
                        IsAntiBotBlocked: false,
                        ErrorCode: "response_too_large",
                        Error: "Розмір відповіді перевищує допустимий ліміт (4 МБ).");
                }

                var (bytes, exceededLimit) = await ReadBoundedBytesAsync(response.Content, _maxResponseBytes, ct)
                    .ConfigureAwait(false);

                if (exceededLimit)
                {
                    return new PriceFetchResult(
                        Success: false,
                        FinalUrl: currentUri.AbsoluteUri,
                        Domain: PriceAndStockExtractor.ExtractDomain(currentUri.AbsoluteUri),
                        StatusCode: statusCode,
                        Content: null,
                        ContentType: response.Content.Headers.ContentType?.MediaType,
                        IsAntiBotBlocked: false,
                        ErrorCode: "response_too_large",
                        Error: "Розмір відповіді перевищує допустимий ліміт (4 МБ).");
                }

                var contentType = response.Content.Headers.ContentType?.MediaType;
                var charsetHeader = response.Content.Headers.ContentType?.CharSet;
                var decoded = DecodeContent(bytes, charsetHeader);
                var domain = PriceAndStockExtractor.ExtractDomain(currentUri.AbsoluteUri);

                var cfMitigated = response.Headers.TryGetValues("cf-mitigated", out var cfValues)
                    && cfValues.Any(v => v.Contains("challenge", StringComparison.OrdinalIgnoreCase));

                if (statusCode is 403 or 429 or 503 || cfMitigated)
                {
                    var hasStructuredOffer = HasStructuredOfferData(decoded, currentUri.AbsoluteUri);
                    if (!hasStructuredOffer)
                    {
                        return new PriceFetchResult(
                            Success: false,
                            FinalUrl: currentUri.AbsoluteUri,
                            Domain: domain,
                            StatusCode: statusCode,
                            Content: decoded,
                            ContentType: contentType,
                            IsAntiBotBlocked: true,
                            ErrorCode: PriceAndStockExtractor.AntiBotErrorCode,
                            Error: PriceAndStockExtractor.AntiBotErrorMessage);
                    }
                }

                if (statusCode < 200 || statusCode >= 300)
                {
                    return new PriceFetchResult(
                        Success: false,
                        FinalUrl: currentUri.AbsoluteUri,
                        Domain: domain,
                        StatusCode: statusCode,
                        Content: decoded,
                        ContentType: contentType,
                        IsAntiBotBlocked: false,
                        ErrorCode: $"http_{statusCode}",
                        Error: $"Сайт повернув помилку HTTP {statusCode}.");
                }

                if (PriceAndStockExtractor.ContainsAntiBotChallengeMarkers(decoded)
                    && !IsLikelyXmlFeed(decoded)
                    && !HasStructuredOfferData(decoded, currentUri.AbsoluteUri))
                {
                    return new PriceFetchResult(
                        Success: false,
                        FinalUrl: currentUri.AbsoluteUri,
                        Domain: domain,
                        StatusCode: statusCode,
                        Content: decoded,
                        ContentType: contentType,
                        IsAntiBotBlocked: true,
                        ErrorCode: PriceAndStockExtractor.AntiBotErrorCode,
                        Error: PriceAndStockExtractor.AntiBotErrorMessage);
                }

                return new PriceFetchResult(
                    Success: true,
                    FinalUrl: currentUri.AbsoluteUri,
                    Domain: domain,
                    StatusCode: statusCode,
                    Content: decoded,
                    ContentType: contentType,
                    IsAntiBotBlocked: false,
                    ErrorCode: null,
                    Error: null);
            }

            return new PriceFetchResult(
                Success: false,
                FinalUrl: currentUri.AbsoluteUri,
                Domain: PriceAndStockExtractor.ExtractDomain(currentUri.AbsoluteUri),
                StatusCode: null,
                Content: null,
                ContentType: null,
                IsAntiBotBlocked: false,
                ErrorCode: "too_many_redirects",
                Error: $"Перевищено ліміт перенаправлень (максимум {MaxRedirects}).");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new PriceFetchResult(
                Success: false,
                FinalUrl: currentUri.AbsoluteUri,
                Domain: PriceAndStockExtractor.ExtractDomain(currentUri.AbsoluteUri),
                StatusCode: null,
                Content: null,
                ContentType: null,
                IsAntiBotBlocked: false,
                ErrorCode: "timeout",
                Error: "Перевищено час очікування відповіді від сайту (15 с).");
        }
        catch (SsrfBlockedException ex)
        {
            return new PriceFetchResult(
                Success: false,
                FinalUrl: currentUri.AbsoluteUri,
                Domain: PriceAndStockExtractor.ExtractDomain(currentUri.AbsoluteUri),
                StatusCode: null,
                Content: null,
                ContentType: null,
                IsAntiBotBlocked: false,
                ErrorCode: "ssrf_blocked",
                Error: ex.Message);
        }
        catch (HttpRequestException ex) when (ex.InnerException is SsrfBlockedException ssrfEx)
        {
            return new PriceFetchResult(
                Success: false,
                FinalUrl: currentUri.AbsoluteUri,
                Domain: PriceAndStockExtractor.ExtractDomain(currentUri.AbsoluteUri),
                StatusCode: null,
                Content: null,
                ContentType: null,
                IsAntiBotBlocked: false,
                ErrorCode: "ssrf_blocked",
                Error: ssrfEx.Message);
        }
        catch (HttpRequestException ex)
        {
            return new PriceFetchResult(
                Success: false,
                FinalUrl: currentUri.AbsoluteUri,
                Domain: PriceAndStockExtractor.ExtractDomain(currentUri.AbsoluteUri),
                StatusCode: ex.StatusCode.HasValue ? (int)ex.StatusCode.Value : null,
                Content: null,
                ContentType: null,
                IsAntiBotBlocked: false,
                ErrorCode: "network_error",
                Error: DescribeConnectionError(ex));
        }
    }

    public async Task<ParsedOfferData> FetchAndParseOfferAsync(
        string url,
        DomainParserProfileData? profile = null,
        HtmlOfferParser? offerParser = null,
        CancellationToken cancellationToken = default)
    {
        var fetch = await FetchContentAsync(url, cancellationToken).ConfigureAwait(false);
        if (!fetch.Success || fetch.Content is null)
        {
            if (fetch.StatusCode is 403 or 429 or 503
                && !string.IsNullOrWhiteSpace(fetch.Content)
                && profile is not null)
            {
                // Allow custom profile extraction only if structured/profile data was explicitly present; otherwise return anti-bot error.
                var parserForBlocked = offerParser ?? new HtmlOfferParser();
                var parsedOnBlocked = parserForBlocked.ParseHtml(fetch.Content, fetch.FinalUrl, profile);
                if (parsedOnBlocked.Success && parsedOnBlocked.SourceMethod is "domain_profile" or "json_ld" or "microdata" or "opengraph")
                {
                    return parsedOnBlocked;
                }
            }

            return new ParsedOfferData(
                Success: false,
                Url: string.IsNullOrWhiteSpace(fetch.FinalUrl) ? url : fetch.FinalUrl,
                Domain: fetch.Domain ?? PriceAndStockExtractor.ExtractDomain(url),
                Title: null,
                ExternalSku: null,
                Price: null,
                OldPrice: null,
                Currency: "UAH",
                InStock: null,
                SourceMethod: fetch.IsAntiBotBlocked ? PriceAndStockExtractor.AntiBotErrorCode : fetch.ErrorCode,
                Error: fetch.Error ?? "Не вдалося завантажити сторінку товару.");
        }

        var parser = offerParser ?? new HtmlOfferParser();
        return parser.ParseHtml(fetch.Content, fetch.FinalUrl, profile);
    }

    public static string DecodeContent(ReadOnlySpan<byte> bytes, string? headerCharset = null)
    {
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        // 1. Check UTF BOMs first.
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes[2..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        }

        // 2. HTTP Content-Type charset header.
        var encoding = TryResolveEncoding(headerCharset);
        if (encoding is not null)
        {
            return encoding.GetString(bytes);
        }

        // 3. Sniff XML prolog or HTML <meta charset> in the first 2 KB.
        var headLen = Math.Min(bytes.Length, 2048);
        var asciiHead = Encoding.Latin1.GetString(bytes[..headLen]);

        var xmlMatch = XmlEncodingRegex.Match(asciiHead);
        if (xmlMatch.Success)
        {
            encoding = TryResolveEncoding(xmlMatch.Groups[1].Value);
            if (encoding is not null)
            {
                return encoding.GetString(bytes);
            }
        }

        var metaMatch = MetaCharsetRegex.Match(asciiHead);
        if (metaMatch.Success)
        {
            encoding = TryResolveEncoding(metaMatch.Groups[1].Value);
            if (encoding is not null)
            {
                return encoding.GetString(bytes);
            }
        }

        // 4. Strict UTF-8 validation; fallback to windows-1251 for Cyrillic bytes.
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        try
        {
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            var cp1251 = TryResolveEncoding("windows-1251") ?? Encoding.UTF8;
            return cp1251.GetString(bytes);
        }
    }

    public void Dispose()
    {
        if (_disposeClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<string?> ValidateHostResolutionAsync(Uri uri, CancellationToken ct)
    {
        var host = uri.DnsSafeHost;
        if (!IsAllowedHost(host, out var hostError))
        {
            return hostError;
        }

        if (IPAddress.TryParse(host, out var literalIp))
        {
            return IsAllowedIpAddress(literalIp)
                ? null
                : "Доступ до приватних і локальних адрес заборонено з міркувань безпеки.";
        }

        IPAddress[] addresses;
        try
        {
            addresses = await _dnsResolver(host, ct).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            return $"Не вдалося визначити адресу сайту «{host}».";
        }

        if (addresses is null || addresses.Length == 0)
        {
            return $"Не вдалося визначити адресу сайту «{host}».";
        }

        foreach (var address in addresses)
        {
            if (!IsAllowedIpAddress(address))
            {
                return "Домен вказує на приватну або локальну адресу; доступ заборонено з міркувань безпеки.";
            }
        }

        return null;
    }

    private static SocketsHttpHandler CreateSafeSocketsHandler(
        Func<string, CancellationToken, ValueTask<IPAddress[]>> dnsResolver)
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = async (context, ct) =>
            {
                var host = context.DnsEndPoint.Host;
                if (!IsAllowedHost(host, out var hostError))
                {
                    throw new SsrfBlockedException(hostError ?? "Доступ до цієї адреси заборонено з міркувань безпеки.");
                }

                IPAddress[] addresses;
                if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
                {
                    addresses = [literal];
                }
                else
                {
                    addresses = await dnsResolver(host, ct).ConfigureAwait(false);
                }

                if (addresses.Length == 0)
                {
                    throw new SsrfBlockedException($"Не вдалося визначити адресу сайту «{host}».");
                }

                foreach (var ip in addresses)
                {
                    if (!IsAllowedIpAddress(ip))
                    {
                        throw new SsrfBlockedException("З'єднання з приватною або локальною адресою заблоковано з міркувань безпеки.");
                    }
                }

                Exception? lastError = null;
                foreach (var ip in addresses)
                {
                    var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                    {
                        NoDelay = true,
                    };

                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(ip, context.DnsEndPoint.Port), ct).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        socket.Dispose();
                        lastError = ex;
                    }
                }

                throw lastError ?? new SocketException((int)SocketError.HostNotFound);
            },
        };
    }

    private static HttpRequestMessage CreateBrowserRequest(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        request.Headers.TryAddWithoutValidation(
            "Accept",
            "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        request.Headers.TryAddWithoutValidation(
            "Accept-Language",
            "uk-UA,uk;q=0.9,en;q=0.7");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        return request;
    }

    private static async Task<(byte[] Bytes, bool ExceededLimit)> ReadBoundedBytesAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            var total = 0;
            while (true)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > maxBytes)
                {
                    return ([], true);
                }

                ms.Write(buffer, 0, read);
            }

            return (ms.ToArray(), false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static Encoding? TryResolveEncoding(string? rawCharset)
    {
        if (string.IsNullOrWhiteSpace(rawCharset))
        {
            return null;
        }

        var normalized = rawCharset.Trim().Trim('"', '\'', ';').ToLowerInvariant();
        normalized = normalized switch
        {
            "utf8" => "utf-8",
            "cp1251" or "win-1251" or "win1251" or "x-cp1251" => "windows-1251",
            _ => normalized,
        };

        try
        {
            return Encoding.GetEncoding(normalized);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static bool IsLikelyXmlFeed(string content)
    {
        var span = content.AsSpan().TrimStart('\uFEFF').TrimStart();
        return span.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
            || span.StartsWith("<yml_catalog", StringComparison.OrdinalIgnoreCase)
            || span.StartsWith("<rss", StringComparison.OrdinalIgnoreCase)
            || span.StartsWith("<feed", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasStructuredOfferData(string html, string url)
    {
        if (!PriceAndStockExtractor.ContainsStructuredProductSignals(html))
        {
            return false;
        }

        var parsed = new HtmlOfferParser().ParseStructuredOnly(html, url);
        return parsed is { Success: true, Price: > 0m };
    }

    private static string DescribeConnectionError(HttpRequestException ex) => ex.HttpRequestError switch
    {
        HttpRequestError.NameResolutionError => "Не вдалося знайти сайт за вказаною адресою.",
        HttpRequestError.ConnectionError => "Не вдалося підключитися до сайту конкурента.",
        HttpRequestError.SecureConnectionError => "Не вдалося встановити захищене з'єднання (SSL/TLS) із сайтом.",
        HttpRequestError.ResponseEnded => "Сайт несподівано розірвав з'єднання під час передавання сторінки.",
        _ when ex.InnerException is System.Security.Authentication.AuthenticationException =>
            "Не вдалося встановити захищене з'єднання (SSL/TLS) із сайтом.",
        _ when ex.InnerException is SocketException =>
            "Не вдалося підключитися до сайту конкурента.",
        _ => "Помилка з'єднання із сайтом конкурента. Спробуйте пізніше.",
    };

    private static async ValueTask<IPAddress[]> DefaultDnsResolverAsync(string host, CancellationToken ct) =>
        await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);

    private sealed class SsrfBlockedException(string message) : Exception(message);
}
