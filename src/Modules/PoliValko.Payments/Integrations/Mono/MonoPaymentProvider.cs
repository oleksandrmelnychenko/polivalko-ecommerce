using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using PoliValko.Payments.Configuration;
using PoliValko.Payments.Integrations.Providers;

namespace PoliValko.Payments.Integrations.Mono;

internal sealed class MonoPaymentProvider(HttpClient http, IOptions<PaymentsOptions> options, MonoWebhookKeys webhookKeys, IPaymentCredentials? credentials = null) : IPaymentProvider
{
    private const int Hryvnia = 980;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    internal sealed record BasketItem(string Name, int Qty, long Sum, string Code, long Total);

    internal sealed record MerchantPaymInfo(string Reference, string Destination, IReadOnlyList<BasketItem> BasketOrder);

    internal sealed record CreateInvoiceBody(long Amount, int Ccy, MerchantPaymInfo MerchantPaymInfo, string RedirectUrl, string WebHookUrl, int Validity, string PaymentType);

    internal sealed record CreateInvoiceResponse(string InvoiceId, string PageUrl);

    internal sealed record InvoiceStatus(
        string InvoiceId,
        string Status,
        string? FailureReason,
        long? Amount,
        long? FinalAmount,
        DateTimeOffset? ModifiedDate,
        IReadOnlyList<CancelListItem>? CancelList = null,
        int? Ccy = null);

    internal sealed record CancelListItem(string Status, string? ExtRef);

    internal sealed record CancelBody(string InvoiceId, string ExtRef, long Amount, IReadOnlyList<BasketItem> Items);

    internal sealed record CancelResponse(string Status, DateTimeOffset? ModifiedDate);

    internal sealed record RemoveBody(string InvoiceId);

    internal sealed record PubKeyResponse(string Key);

    public string Name => PaymentProviderNames.Mono;

    public bool CanFindRefunds => true;

    public async Task<CreatedInvoice> CreateInvoiceAsync(InvoiceRequest request, CancellationToken ct)
    {
        var body = new CreateInvoiceBody(
            Kopecks(request.Amount),
            Hryvnia,
            new MerchantPaymInfo(
                $"{request.OrderNumber}/{request.PaymentId:N}",
                $"Оплата замовлення {request.OrderNumber}",
                Basket(request.Basket)),
            request.RedirectUrl,
            request.WebhookUrl,
            (int)Math.Max(60, (request.ExpiresAt - DateTimeOffset.UtcNow).TotalSeconds),
            "debit");

        using var response = await SendAsync(HttpMethod.Post, "/api/merchant/invoice/create", body, ct);
        var created = await response.Content.ReadFromJsonAsync<CreateInvoiceResponse>(Json, ct)
            ?? throw new InvalidOperationException("Порожня відповідь monobank на створення рахунку.");
        return new CreatedInvoice(created.InvoiceId, created.PageUrl);
    }

    public async Task<ProviderPaymentStatus> GetStatusAsync(string providerPaymentId, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/merchant/invoice/status?invoiceId={Uri.EscapeDataString(providerPaymentId)}", null, ct);
        var status = await response.Content.ReadFromJsonAsync<InvoiceStatus>(Json, ct)
            ?? throw new InvalidOperationException("Порожня відповідь monobank на запит статусу.");
        return ToStatus(status);
    }

    public async Task<ProviderPaymentStatus> ParseWebhookAsync(byte[] body, IHeaderDictionary headers, CancellationToken ct)
    {
        var signature = headers["X-Sign"].ToString();
        if (signature.Length == 0)
        {
            throw new PaymentWebhookRejectedException("Немає заголовка X-Sign.");
        }

        if (!IsSignatureEncodingValid(signature))
        {
            throw new PaymentWebhookRejectedException("Підпис X-Sign не збігається.");
        }

        // The signing key belongs to the merchant token: a token changed in the console drops the cached key.
        await webhookKeys.UseTokenAsync(await TokenAsync(ct), ct);
        var cachedKey = webhookKeys.Current;
        if ((cachedKey is null || !Verify(body, signature, cachedKey)) &&
            (await webhookKeys.RefreshAsync(FetchKeyAsync, ct) is not { } refreshedKey || !Verify(body, signature, refreshedKey)))
        {
            throw new PaymentWebhookRejectedException("Підпис X-Sign не збігається.");
        }

        var status = JsonSerializer.Deserialize<InvoiceStatus>(body, Json)
            ?? throw new PaymentWebhookRejectedException("Порожнє повідомлення.");
        return ToStatus(status);
    }

    private static string? ErrorText(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("errText", out var err)
                && err.ValueKind == JsonValueKind.String
                && err.GetString() is { Length: > 0 } text
                    ? (text.Length > 300 ? text[..300] : text)
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<ProviderRefundResult> RefundAsync(string providerPaymentId, string reference, decimal amount, IReadOnlyList<PaymentBasketItem> items, CancellationToken ct)
    {
        var body = new CancelBody(providerPaymentId, reference, Kopecks(amount), Basket(items));
        using var response = await SendAsync(HttpMethod.Post, "/api/merchant/invoice/cancel", body, ct, throwOnError: false);
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (IsTransient(response.StatusCode))
            {
                // monobank may have accepted the request; the caller checks cancelList before sending it again.
                throw new HttpRequestException($"monobank /api/merchant/invoice/cancel: {(int)response.StatusCode} {text}");
            }

            return ProviderRefundResult.Failed(ErrorText(text) is { } reason
                ? $"monobank відхилив повернення коштів: {reason}"
                : $"monobank відхилив повернення коштів (код {(int)response.StatusCode}).");
        }

        var result = await response.Content.ReadFromJsonAsync<CancelResponse>(Json, ct);
        return ToRefund(result?.Status);
    }

    public async Task<ProviderRefundResult?> FindRefundAsync(string providerPaymentId, string reference, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/merchant/invoice/status?invoiceId={Uri.EscapeDataString(providerPaymentId)}", null, ct);
        var status = await response.Content.ReadFromJsonAsync<InvoiceStatus>(Json, ct)
            ?? throw new InvalidOperationException("Порожня відповідь monobank на запит статусу.");
        var cancel = status.CancelList?.FirstOrDefault(c => string.Equals(c.ExtRef, reference, StringComparison.Ordinal));
        return cancel is null ? null : ToRefund(cancel.Status);
    }

    public async Task<bool> CancelInvoiceAsync(string providerPaymentId, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/merchant/invoice/remove", new RemoveBody(providerPaymentId), ct, throwOnError: false);
        if (IsTransient(response.StatusCode))
        {
            throw new HttpRequestException($"monobank /api/merchant/invoice/remove: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(ct)}");
        }

        // monobank refuses to invalidate an invoice that has already been paid.
        return response.IsSuccessStatusCode;
    }

    internal static ProviderRefundResult ToRefund(string? status) => status switch
    {
        "success" => ProviderRefundResult.Succeeded,
        "failure" => ProviderRefundResult.Failed("monobank повідомив про невдале повернення."),
        _ => ProviderRefundResult.Processing,
    };

    private static bool IsTransient(HttpStatusCode code) =>
        (int)code >= 500 || code is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests;

    private static bool IsSignatureEncodingValid(string signature)
    {
        Span<byte> buffer = stackalloc byte[160];
        return signature.Length <= 216 && Convert.TryFromBase64String(signature, buffer, out var length) && length > 0;
    }

    internal static bool Verify(byte[] body, string signatureBase64, string publicKeyBase64)
    {
        try
        {
            using var ecdsa = ECDsa.Create();
            ImportKey(ecdsa, publicKeyBase64);
            return ecdsa.VerifyData(body, Convert.FromBase64String(signatureBase64), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    internal static ProviderPaymentStatus ToStatus(InvoiceStatus status)
    {
        var unexpectedCurrency = status.Ccy is { } ccy && ccy != Hryvnia;
        var state = unexpectedCurrency && status.Status is "success" or "hold"
            ? ProviderPaymentState.Failed
            : status.Status switch
            {
                "success" => ProviderPaymentState.Succeeded,
                "failure" => ProviderPaymentState.Failed,
                "expired" => ProviderPaymentState.Expired,
                "reversed" => ProviderPaymentState.Reversed,
                "processing" or "hold" => ProviderPaymentState.Processing,
                _ => ProviderPaymentState.Created,
            };
        return new(
            status.InvoiceId,
            state,
            (status.FinalAmount ?? status.Amount) is { } kop ? kop / 100m : null,
            status.ModifiedDate,
            unexpectedCurrency ? "Неочікувана валюта платежу." : status.FailureReason)
        {
            RemainingAmount = status.Status == "reversed" && status.FinalAmount is { } final ? final / 100m : null,
        };
    }

    private async Task<string> FetchKeyAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/merchant/pubkey", null, ct);
        var responseBody = await response.Content.ReadFromJsonAsync<PubKeyResponse>(Json, ct);
        var key = responseBody?.Key ?? throw new InvalidOperationException("monobank не повернув публічний ключ.");
        using var ecdsa = ECDsa.Create();
        ImportKey(ecdsa, key);
        return key;
    }

    private static void ImportKey(ECDsa ecdsa, string key) =>
        ecdsa.ImportFromPem(Encoding.ASCII.GetString(Convert.FromBase64String(key)));

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct, bool throwOnError = true)
    {
        var token = await TokenAsync(ct);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("Не задано ключ доступу (токен) monobank: вставте його в консолі, розділ «Оплата й чеки».");
        }

        using var request = new HttpRequestMessage(method, $"{options.Value.Mono.BaseUrl.TrimEnd('/')}{path}");
        request.Headers.Add("X-Token", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        }

        var response = await http.SendAsync(request, ct);
        if (throwOnError && !response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            response.Dispose();
            throw new HttpRequestException($"monobank {path}: {(int)response.StatusCode} {text}");
        }

        return response;
    }

    /// <summary>Checks a token: monobank answers with the merchant's name only for a valid one.</summary>
    public async Task<string> CheckAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/merchant/details", null, ct);
        var details = await response.Content.ReadFromJsonAsync<MerchantDetails>(Json, ct);
        return details?.MerchantName ?? details?.MerchantId ?? "monobank";
    }

    internal sealed record MerchantDetails(string? MerchantId, string? MerchantName);

    private async Task<string?> TokenAsync(CancellationToken ct) =>
        credentials is null ? options.Value.Mono.Token : await credentials.MonoTokenAsync(ct);

    private static long Kopecks(decimal amount) => (long)decimal.Round(amount * 100, 0, MidpointRounding.AwayFromZero);

    private static List<BasketItem> Basket(IReadOnlyList<PaymentBasketItem> items) =>
        items.Select(i => new BasketItem(i.Name, i.Quantity, Kopecks(i.UnitPrice), i.Code, Kopecks(i.UnitPrice * i.Quantity))).ToList();
}
