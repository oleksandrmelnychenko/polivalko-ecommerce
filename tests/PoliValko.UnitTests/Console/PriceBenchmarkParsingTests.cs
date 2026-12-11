using System.Net;
using System.Net.Http.Headers;
using System.Text;
using PoliValko.Console.Features.PriceBenchmarks.Parsing;

namespace PoliValko.UnitTests;

public sealed class PriceBenchmarkParsingTests
{
    private const string ExpectedAntiBotMessage =
        "Сайт захищений антибот-перевіркою (CAPTCHA/Cloudflare) — вкажіть ціну вручну або використайте прайс-лист (XML/YML)";

    private readonly HtmlOfferParser _offerParser = new();
    private readonly CatalogFeedParser _feedParser = new();
    private readonly SmartProductMatcher _matcher = new();

    [Fact]
    public void JsonLd_parses_graph_aggregate_offer_trailing_commas_and_availability()
    {
        const string html = """
            <!DOCTYPE html>
            <html lang="uk">
            <head>
              <script type="application/ld+json">
              {
                "@context": "https://schema.org",
                "@graph": [
                  {
                    "@type": "BreadcrumbList",
                    "name": "Головна > Полив"
                  },
                  {
                    "@type": ["Product", "IndividualProduct"],
                    "name": "Роторний дощувач Hunter PGP-ADJ 3/4\"",
                    "sku": "PGP-ADJ",
                    "offers": {
                      "@type": "AggregateOffer",
                      "lowPrice": "645.5",
                      "highPrice": "790.00",
                      "priceCurrency": "UAH",
                      "availability": "https://schema.org/InStock",
                    },
                  }
                ]
              }
              </script>
            </head>
            <body><h1>Інший заголовок</h1></body>
            </html>
            """;

        var result = _offerParser.ParseHtml(html, "https://www.agro-poliv.com.ua/p/hunter-pgp-adj");

        result.Success.ShouldBeTrue();
        result.Domain.ShouldBe("agro-poliv.com.ua");
        result.SourceMethod.ShouldBe("json_ld");
        result.Title.ShouldBe("Роторний дощувач Hunter PGP-ADJ 3/4\"");
        result.ExternalSku.ShouldBe("PGP-ADJ");
        result.Price.ShouldBe(645.50m);
        result.OldPrice.ShouldBe(790.00m);
        result.Currency.ShouldBe("UAH");
        result.InStock.ShouldBe(true);
        result.Error.ShouldBeNull();
    }

    [Theory]
    [InlineData("https://schema.org/InStock", true)]
    [InlineData("http://schema.org/LimitedAvailability", true)]
    [InlineData("https://schema.org/OutOfStock", false)]
    [InlineData("https://schema.org/SoldOut", false)]
    [InlineData("https://schema.org/Discontinued", false)]
    [InlineData("https://schema.org/PreOrder", false)]
    public void JsonLd_maps_schema_availability_statuses_and_price_specification(string schemaAvailability, bool expectedInStock)
    {
        var html = $$"""
            <html><head>
            <script type="application/ld+json">
            {
              "@context": "https://schema.org",
              "@type": "ProductGroup",
              "name": "Форсунка ротатор Hunter MP2000",
              "mpn": "MP2000-90",
              "offers": [
                {
                  "@type": "Offer",
                  "availability": "{{schemaAvailability}}",
                  "priceSpecification": [
                    {
                      "@type": "UnitPriceSpecification",
                      "price": "285.00",
                      "priceCurrency": "UAH"
                    },
                    {
                      "@type": "UnitPriceSpecification",
                      "priceType": "https://schema.org/StrikethroughPrice",
                      "price": "340.00",
                      "priceCurrency": "UAH"
                    }
                  ]
                }
              ]
            }
            </script>
            </head><body></body></html>
            """;

        var result = _offerParser.ParseHtml(html, "https://poliv.example.ua/mp2000");

        result.Success.ShouldBeTrue();
        result.SourceMethod.ShouldBe("json_ld");
        result.ExternalSku.ShouldBe("MP2000-90");
        result.Price.ShouldBe(285.00m);
        result.OldPrice.ShouldBe(340.00m);
        result.InStock.ShouldBe(expectedInStock);
    }

    [Fact]
    public void Microdata_extracts_content_attributes_and_ignores_equal_or_lower_old_price()
    {
        const string html = """
            <html>
            <body>
              <nav itemscope itemtype="https://schema.org/BreadcrumbList">
                <span itemprop="name">Каталог</span>
              </nav>
              <div itemscope itemtype="https://schema.org/Product">
                <h1 itemprop="name">Крапельна стрічка Irritec 16 мм 100 м</h1>
                <span itemprop="sku">Артикул: IRR-16-100</span>
                <div itemprop="offers" itemscope itemtype="https://schema.org/Offer">
                  <meta itemprop="priceCurrency" content="UAH" />
                  <span itemprop="price" content="315.4">315,40 грн</span>
                  <span itemprop="oldPrice" content="315.40">315,40 грн</span>
                  <link itemprop="availability" href="https://schema.org/OutOfStock" />
                </div>
              </div>
            </body>
            </html>
            """;

        var result = _offerParser.ParseHtml(html, "https://shop.example.ua/irritec-16");

        result.Success.ShouldBeTrue();
        result.SourceMethod.ShouldBe("microdata");
        result.Title.ShouldBe("Крапельна стрічка Irritec 16 мм 100 м");
        result.ExternalSku.ShouldBe("IRR-16-100");
        result.Price.ShouldBe(315.40m);
        result.OldPrice.ShouldBeNull();
        result.Currency.ShouldBe("UAH");
        result.InStock.ShouldBe(false);
    }

    [Fact]
    public void OpenGraph_uses_sale_price_and_promotes_regular_price_to_old_price()
    {
        const string html = """
            <html>
            <head>
              <meta property="og:title" content="Кран стартовий з підтиском 16 мм" />
              <meta property="product:price:amount" content="18.00" />
              <meta property="product:sale_price:amount" content="14.50" />
              <meta property="product:price:currency" content="UAH" />
              <meta property="product:availability" content="in stock" />
              <meta property="product:retailer_item_id" content="KR-16-START" />
            </head>
            <body></body>
            </html>
            """;

        var result = _offerParser.ParseHtml(html, "https://og-shop.example.ua/item/kr-16");

        result.Success.ShouldBeTrue();
        result.SourceMethod.ShouldBe("opengraph");
        result.Title.ShouldBe("Кран стартовий з підтиском 16 мм");
        result.ExternalSku.ShouldBe("KR-16-START");
        result.Price.ShouldBe(14.50m);
        result.OldPrice.ShouldBe(18.00m);
        result.Currency.ShouldBe("UAH");
        result.InStock.ShouldBe(true);
    }

    [Fact]
    public void Heuristic_parses_prom_horoshop_and_woocommerce_markup_with_nbsp_and_ukrainian_stock()
    {
        var promHtml = """
            <html><body>
              <h1 data-qaid="product_name">Трійник компресійний Unidelta 25 мм</h1>
              <span data-qaid="product_code">Код: UNI-TEE-25</span>
              <span data-qaid="presence_data">Готовий до відправки</span>
              <div data-qaid="old_price">112,00 грн</div>
              <div data-qaid="product_price">94,50 грн</div>
            </body></html>
            """;

        var promResult = _offerParser.ParseHtml(promHtml, "https://prom.ua/p12345-trijnik.html");
        promResult.Success.ShouldBeTrue();
        promResult.SourceMethod.ShouldBe("heuristic");
        promResult.Title.ShouldBe("Трійник компресійний Unidelta 25 мм");
        promResult.ExternalSku.ShouldBe("UNI-TEE-25");
        promResult.Price.ShouldBe(94.50m);
        promResult.OldPrice.ShouldBe(112.00m);
        promResult.InStock.ShouldBe(true);

        var horoshopHtml =
            "<html><body>" +
            "<h1 class=\"product-title\">Шланг поливальний Bradas 3/4\" 50м</h1>" +
            "<div class=\"product-header__code\">Артикул: BRD-34-50</div>" +
            "<div class=\"product-presence\">Немає в наявності</div>" +
            "<div class=\"product-price\">" +
            "  <div class=\"product-price__old\">1\u00A0599,00 грн</div>" +
            "  <div class=\"product-price__item\">1\u00A0299,50 ₴</div>" +
            "</div>" +
            "</body></html>";

        var horoshopResult = _offerParser.ParseHtml(horoshopHtml, "https://horoshop-demo.com.ua/shlang");
        horoshopResult.Success.ShouldBeTrue();
        horoshopResult.SourceMethod.ShouldBe("heuristic");
        horoshopResult.ExternalSku.ShouldBe("BRD-34-50");
        horoshopResult.Price.ShouldBe(1299.50m);
        horoshopResult.OldPrice.ShouldBe(1599.00m);
        horoshopResult.InStock.ShouldBe(false);

        const string wooHtml = """
            <html><body>
              <h1>Клапан електромагнітний Hunter PGV-101G 1"</h1>
              <p class="stock out-of-stock">Під замовлення</p>
              <p class="price"><del>1 450.00 ₴</del> <ins>1 180.00 ₴</ins></p>
            </body></html>
            """;

        var wooResult = _offerParser.ParseHtml(wooHtml, "https://woo-poliv.com.ua/pgv-101g");
        wooResult.Success.ShouldBeTrue();
        wooResult.SourceMethod.ShouldBe("heuristic");
        wooResult.Price.ShouldBe(1180.00m);
        wooResult.OldPrice.ShouldBe(1450.00m);
        wooResult.InStock.ShouldBe(false);
    }

    [Fact]
    public void DomainProfile_overrides_lower_layers_using_css_attribute_and_regex_selectors()
    {
        const string html = """
            <html>
            <head>
              <script type="application/ld+json">
              {"@type":"Product","name":"JSON Title","offers":{"@type":"Offer","price":"999.00"}}
              </script>
            </head>
            <body>
              <div id="product-box" class="card">
                <h1 class="prod-title">Фільтр дисковий 3/4" Irritec</h1>
                <div class="price-wrap">
                  <span class="vip-price" data-raw="412,80">412,80 грн</span>
                </div>
                <div class="badge-state">Відвантаження сьогодні</div>
              </div>
              <script>window.__BOOT = {"old_uah": "480.00", "vendor_sku": "FLT-DSC-34"};</script>
            </body>
            </html>
            """;

        var profile = new DomainParserProfileData(
            PriceSelector: "#product-box .price-wrap span.vip-price@data-raw",
            OldPriceSelector: @"regex:""old_uah""\s*:\s*""([0-9.]+)""",
            AvailabilitySelector: ".card .badge-state",
            TitleSelector: "h1.prod-title",
            SkuSelector: @"regex:""vendor_sku""\s*:\s*""([A-Z0-9\-]+)""",
            InStockPatterns: "відвантаження сьогодні|є на складі",
            OutOfStockPatterns: "очікуємо");

        var result = _offerParser.ParseHtml(html, "https://custom.example.ua/filter", profile);

        result.Success.ShouldBeTrue();
        result.SourceMethod.ShouldBe("domain_profile");
        result.Title.ShouldBe("Фільтр дисковий 3/4\" Irritec");
        result.ExternalSku.ShouldBe("FLT-DSC-34");
        result.Price.ShouldBe(412.80m);
        result.OldPrice.ShouldBe(480.00m);
        result.InStock.ShouldBe(true);
    }

    [Fact]
    public async Task AntiBot_and_captcha_responses_return_graceful_ukrainian_error_without_bypass()
    {
        const string turnstileHtml = """
            <!DOCTYPE html>
            <html>
            <head><title>Just a moment...</title></head>
            <body>
              <div class="cf-turnstile" data-sitekey="0x4AAAAAA"></div>
              <script src="https://challenges.cloudflare.com/turnstile/v0/api.js"></script>
            </body>
            </html>
            """;

        var htmlParsed = _offerParser.ParseHtml(turnstileHtml, "https://protected-shop.com.ua/item/123");
        htmlParsed.Success.ShouldBeFalse();
        htmlParsed.Price.ShouldBeNull();
        htmlParsed.Error.ShouldBe(ExpectedAntiBotMessage);

        using var handler = new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("<html><body>Cloudflare Ray ID</body></html>", Encoding.UTF8, "text/html"),
            });

        using var fetcher = new SafePriceHttpFetcher(
            handler,
            dnsResolver: (_, _) => ValueTask.FromResult(new[] { IPAddress.Parse("93.184.216.34") }));

        var fetchedOffer = await fetcher.FetchAndParseOfferAsync(
            "https://protected-shop.com.ua/item/123",
            cancellationToken: TestContext.Current.CancellationToken);

        fetchedOffer.Success.ShouldBeFalse();
        fetchedOffer.Error.ShouldBe(ExpectedAntiBotMessage);
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("127.255.0.1", false)]
    [InlineData("10.0.0.1", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.254", false)]
    [InlineData("172.15.255.1", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("192.168.1.100", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("100.127.255.254", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fd12:3456:789a::1", false)]
    [InlineData("ff02::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:10.10.1.5", false)]
    [InlineData("::ffff:169.254.169.254", false)]
    [InlineData("93.184.216.34", true)]
    [InlineData("2606:2800:220:1:248:1893:25c8:1946", true)]
    public void Ssrf_ip_classifier_rejects_private_loopback_link_local_cgnat_ula_and_multicast(
        string ipText,
        bool expectedAllowed)
    {
        var ip = IPAddress.Parse(ipText);
        SafePriceHttpFetcher.IsAllowedIpAddress(ip).ShouldBe(expectedAllowed);
    }

    [Theory]
    [InlineData("http://localhost:8080/admin")]
    [InlineData("https://api.localhost/items")]
    [InlineData("http://printer.local/feed.xml")]
    [InlineData("https://metadata.google.internal/computeMetadata/v1/")]
    [InlineData("http://127.0.0.1/secret")]
    [InlineData("http://[::1]:5080/api")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("ftp://shop.example.ua/feed.xml")]
    [InlineData("https://admin:secret@shop.example.ua/item")]
    public async Task Ssrf_fetcher_blocks_disallowed_urls_dns_rebinding_and_private_redirects(string blockedUrl)
    {
        var handlerCalled = false;
        using var handler = new StubHttpMessageHandler(_ =>
        {
            handlerCalled = true;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var fetcher = new SafePriceHttpFetcher(handler);
        var res = await fetcher.FetchContentAsync(blockedUrl, TestContext.Current.CancellationToken);

        res.Success.ShouldBeFalse();
        handlerCalled.ShouldBeFalse();
    }

    [Fact]
    public async Task Ssrf_fetcher_blocks_redirect_to_private_network_and_decodes_windows_1251()
    {
        // 1. Redirect from public domain -> 192.168.1.1 must be blocked before connecting to 192.168.1.1.
        var calls = 0;
        using var redirectHandler = new StubHttpMessageHandler(req =>
        {
            calls++;
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri("http://192.168.1.1/router-admin");
            return resp;
        });

        using var redirectFetcher = new SafePriceHttpFetcher(
            redirectHandler,
            dnsResolver: (_, _) => ValueTask.FromResult(new[] { IPAddress.Parse("93.184.216.34") }));

        var redirectResult = await redirectFetcher.FetchContentAsync(
            "https://public-shop.com.ua/go",
            TestContext.Current.CancellationToken);

        redirectResult.Success.ShouldBeFalse();
        redirectResult.ErrorCode.ShouldBe("ssrf_redirect_blocked");
        calls.ShouldBe(1);

        // 2. Windows-1251 Cyrillic decoding + Accept-Language header check.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp1251 = Encoding.GetEncoding("windows-1251");
        const string cyrillicHtml = "<html><head><meta charset=\"windows-1251\"></head><body><h1>Трійник затискний 16 мм</h1><div class=\"price\">48,50 грн</div></body></html>";
        var cp1251Bytes = cp1251.GetBytes(cyrillicHtml);

        string? capturedAcceptLanguage = null;
        using var cp1251Handler = new StubHttpMessageHandler(req =>
        {
            capturedAcceptLanguage = string.Join(",", req.Headers.GetValues("Accept-Language"));
            var content = new ByteArrayContent(cp1251Bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        using var cp1251Fetcher = new SafePriceHttpFetcher(
            cp1251Handler,
            dnsResolver: (_, _) => ValueTask.FromResult(new[] { IPAddress.Parse("93.184.216.34") }));

        var parsedCp1251 = await cp1251Fetcher.FetchAndParseOfferAsync(
            "https://legacy-poliv.com.ua/item/48",
            cancellationToken: TestContext.Current.CancellationToken);

        capturedAcceptLanguage.ShouldNotBeNull();
        capturedAcceptLanguage.ShouldContain("uk-UA");
        parsedCp1251.Success.ShouldBeTrue();
        parsedCp1251.Title.ShouldBe("Трійник затискний 16 мм");
        parsedCp1251.Price.ShouldBe(48.50m);
    }

    [Fact]
    public void CatalogFeedParser_parses_yml_google_merchant_csv_and_html_category_cards()
    {
        const string yml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE yml_catalog SYSTEM "shops.dtd">
            <yml_catalog date="2026-12-06 12:00">
              <shop>
                <offers>
                  <offer id="1001" available="true">
                    <url>/p/hunter-mp2000</url>
                    <price>289.00</price>
                    <oldprice>330.00</oldprice>
                    <name>Форсунка ротатор Hunter MP2000 90-210</name>
                    <vendorCode>MP2000</vendorCode>
                    <barcode>0611698119209</barcode>
                    <picture>/img/mp2000.jpg</picture>
                  </offer>
                  <offer id="1002" available="false" type="vendor.model">
                    <url>https://competitor.ua/p/gardena-18201</url>
                    <price>199</price>
                    <oldprice>150</oldprice>
                    <typePrefix>Конектор</typePrefix>
                    <vendor>Gardena</vendor>
                    <model>18201</model>
                  </offer>
                </offers>
              </shop>
            </yml_catalog>
            """;

        var ymlItems = _feedParser.ParseContent(yml, "https://competitor.ua");
        ymlItems.Count.ShouldBe(2);
        ymlItems[0].Url.ShouldBe("https://competitor.ua/p/hunter-mp2000");
        ymlItems[0].Title.ShouldBe("Форсунка ротатор Hunter MP2000 90-210");
        ymlItems[0].ExternalSku.ShouldBe("MP2000");
        ymlItems[0].Barcode.ShouldBe("0611698119209");
        ymlItems[0].Price.ShouldBe(289.00m);
        ymlItems[0].OldPrice.ShouldBe(330.00m);
        ymlItems[0].InStock.ShouldBe(true);
        ymlItems[0].ImageUrl.ShouldBe("https://competitor.ua/img/mp2000.jpg");

        ymlItems[1].Title.ShouldBe("Конектор Gardena 18201");
        ymlItems[1].Price.ShouldBe(199.00m);
        ymlItems[1].OldPrice.ShouldBeNull();
        ymlItems[1].InStock.ShouldBe(false);

        const string googleMerchantXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0" xmlns:g="http://base.google.com/ns/1.0">
              <channel>
                <item>
                  <g:id>GM-55</g:id>
                  <g:mpn>PGP-ADJ</g:mpn>
                  <g:gtin>0611698107510</g:gtin>
                  <title>Дощувач роторний Hunter PGP-ADJ</title>
                  <link>https://merchant-shop.ua/pgp-adj</link>
                  <g:price>780.00 UAH</g:price>
                  <g:sale_price>655.00 UAH</g:sale_price>
                  <g:availability>in_stock</g:availability>
                </item>
              </channel>
            </rss>
            """;

        var merchantItems = _feedParser.ParseContent(googleMerchantXml, "https://merchant-shop.ua");
        merchantItems.Count.ShouldBe(1);
        merchantItems[0].ExternalSku.ShouldBe("PGP-ADJ");
        merchantItems[0].Barcode.ShouldBe("0611698107510");
        merchantItems[0].Price.ShouldBe(655.00m);
        merchantItems[0].OldPrice.ShouldBe(780.00m);
        merchantItems[0].InStock.ShouldBe(true);

        const string csv = """
            Назва;Ціна;Стара ціна;Артикул;Посилання;Наявність
            Трійник затискний 16 мм;42,50;50,00;TR-16;/catalog/tr-16;В наявності
            """;

        var csvItems = _feedParser.ParseContent(csv, "https://csv-shop.ua");
        csvItems.Count.ShouldBe(1);
        csvItems[0].Url.ShouldBe("https://csv-shop.ua/catalog/tr-16");
        csvItems[0].Price.ShouldBe(42.50m);
        csvItems[0].OldPrice.ShouldBe(50.00m);
        csvItems[0].ExternalSku.ShouldBe("TR-16");
        csvItems[0].InStock.ShouldBe(true);

        const string categoryHtml = """
            <html><body>
              <div class="products-grid">
                <div data-qaid="product_block">
                  <a href="/p/kran-25-12">Кран кульовий 25 мм x 1/2" ВР</a>
                  <span data-qaid="old_price">120 грн</span>
                  <span data-qaid="product_price">98,50 грн</span>
                  <span>Є в наявності</span>
                </div>
                <div data-qaid="product_block">
                  <a href="/p/kran-25-34">Кран кульовий 25 мм x 3/4" ВР</a>
                  <span data-qaid="product_price">105,00 грн</span>
                  <span>Товар закінчився</span>
                </div>
              </div>
            </body></html>
            """;

        var htmlCards = _feedParser.ParseContent(categoryHtml, "https://cat-shop.ua");
        htmlCards.Count.ShouldBe(2);
        htmlCards[0].Url.ShouldBe("https://cat-shop.ua/p/kran-25-12");
        htmlCards[0].Price.ShouldBe(98.50m);
        htmlCards[0].OldPrice.ShouldBe(120.00m);
        htmlCards[0].InStock.ShouldBe(true);
        htmlCards[1].Price.ShouldBe(105.00m);
        htmlCards[1].InStock.ShouldBe(false);
    }

    [Fact]
    public void SmartProductMatcher_matches_exact_sku_brand_models_and_strictly_discriminates_irrigation_dimensions()
    {
        var idTee16 = Guid.Parse("11111111-1111-1111-1111-111111111116");
        var idTee25 = Guid.Parse("11111111-1111-1111-1111-111111111125");
        var idTee25x16 = Guid.Parse("11111111-1111-1111-1111-111111112516");
        var idValve12 = Guid.Parse("22222222-2222-2222-2222-222222220012");
        var idValve34 = Guid.Parse("22222222-2222-2222-2222-222222220034");
        var idMp2000 = Guid.Parse("33333333-3333-3333-3333-333333332000");
        var idGardena = Guid.Parse("44444444-4444-4444-4444-444444418201");

        IReadOnlyList<CatalogProductCandidateInput> catalog =
        [
            new(idTee16, "UNI-T16", "Трійник компресійний Unidelta 16 мм", "Unidelta", ["8012345000016"]),
            new(idTee25, "UNI-T25", "Трійник компресійний Unidelta 25 мм", "Unidelta", ["8012345000025"]),
            new(idTee25x16, "UNI-TR2516", "Трійник перехідний Unidelta 25х16х25 мм", "Unidelta", []),
            new(idValve12, "VLV-25-12F", "Кран кульовий ПНД 25 мм х 1/2\" ВР", "Santehplast", []),
            new(idValve34, "VLV-25-34F", "Кран кульовий ПНД 25 мм х 3/4\" ВР", "Santehplast", []),
            new(idMp2000, "HNT-MP2000", "Форсунка ротатор Hunter MP2000 (90-210°)", "Hunter", ["0611698119209"]),
            new(idGardena, "GRD-18201", "Конектор стандартний швидкознімний Gardena 18201-20 1/2\"", "Gardena", []),
        ];

        // 1. Exact SKU match -> 0.98
        var exactSkuExternal = new ParsedCatalogItemData(
            "https://s.ua/1",
            "Трійник ПЕ 25",
            "uni-t25",
            null,
            95m,
            null,
            true,
            null);

        var skuMatches = _matcher.SuggestMatches(exactSkuExternal, catalog);
        skuMatches.ShouldNotBeEmpty();
        skuMatches[0].ProductId.ShouldBe(idTee25);
        skuMatches[0].Confidence.ShouldBe(0.98);
        skuMatches[0].MatchReason.ShouldBe("Точний збіг артикула / штрихкоду");

        // 2. Brand + Model code match (even with Cyrillic transliteration "Хантер МР2000" and Gardena "18201" vs "18201-20") -> 0.85..0.95
        var mpExternal = new ParsedCatalogItemData(
            "https://s.ua/2",
            "Сопло ротатор Хантер МР2000 90-210",
            null,
            null,
            290m,
            null,
            true,
            null);

        var mpMatches = _matcher.SuggestMatches(mpExternal, catalog);
        mpMatches.ShouldNotBeEmpty();
        mpMatches[0].ProductId.ShouldBe(idMp2000);
        mpMatches[0].Confidence.ShouldBeInRange(0.85, 0.95);

        var gardenaExternal = new ParsedCatalogItemData(
            "https://s.ua/3",
            "Конектор Gardena 18201 для шланга 1/2\"",
            null,
            null,
            210m,
            null,
            true,
            null);

        var gardenaMatches = _matcher.SuggestMatches(gardenaExternal, catalog);
        gardenaMatches.ShouldNotBeEmpty();
        gardenaMatches[0].ProductId.ShouldBe(idGardena);
        gardenaMatches[0].Confidence.ShouldBeInRange(0.85, 0.95);

        // 3. Diameter conflict guard: 16 мм tee MUST match 16 мм tee and NEVER suggest 25 мм tee or 25x16 reducing tee!
        var tee16External = new ParsedCatalogItemData(
            "https://s.ua/4",
            "Трійник затискний для труби Unidelta 16мм",
            null,
            null,
            68m,
            null,
            true,
            null);

        var tee16Matches = _matcher.SuggestMatches(tee16External, catalog);
        tee16Matches.ShouldNotBeEmpty();
        tee16Matches[0].ProductId.ShouldBe(idTee16);
        tee16Matches.ShouldNotContain(m => m.ProductId == idTee25);
        tee16Matches.ShouldNotContain(m => m.ProductId == idTee25x16);

        // 4. Thread conflict guard: 25 мм x 1/2" valve MUST match 1/2" valve and NEVER suggest 3/4" valve!
        var valve12External = new ParsedCatalogItemData(
            "https://s.ua/5",
            "Кран шаровий затискний 25мм x 1/2'' внутр. різьба Santehplast",
            null,
            null,
            110m,
            null,
            true,
            null);

        var valveMatches = _matcher.SuggestMatches(valve12External, catalog);
        valveMatches.ShouldNotBeEmpty();
        valveMatches[0].ProductId.ShouldBe(idValve12);
        valveMatches.ShouldNotContain(m => m.ProductId == idValve34);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
