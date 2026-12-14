using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PoliValko.Fiscal.Configuration;
using PoliValko.Fiscal.Contracts;
using PoliValko.Fiscal.Features.Settings;
using PoliValko.Fiscal.Integrations.Providers;

namespace PoliValko.Fiscal.Integrations.Checkbox;

internal sealed class CheckboxFiscalProvider(HttpClient http, IOptions<FiscalOptions> options, ICheckboxCredentials credentials, TimeProvider? time = null, ILogger<CheckboxFiscalProvider>? logger = null) : IFiscalProvider
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Checkbox closes a shift by itself after 24 hours, and a receipt cannot be issued in an expired shift.
    // A shift that is about to expire is closed here and a fresh one is opened.
    private static readonly TimeSpan MaxShiftAge = TimeSpan.FromHours(23) + TimeSpan.FromMinutes(50);

    private const int PollAttempts = 10;

    private static readonly HttpStatusCode[] NotFoundOnly = [HttpStatusCode.NotFound];

    private static readonly HttpStatusCode[] ConflictOnly = [HttpStatusCode.Conflict];

    private static readonly HttpStatusCode[] ConflictOrNotFound = [HttpStatusCode.Conflict, HttpStatusCode.NotFound];

    private readonly TimeProvider _clock = time ?? TimeProvider.System;

    internal sealed record SignIn(string Login, string Password);

    internal sealed record Token(string AccessToken);

    internal sealed record ShiftBalance(long? Balance = null);

    internal sealed record Shift(Guid Id, string Status, DateTimeOffset? OpenedAt = null, ShiftBalance? Balance = null);

    internal sealed record Good(string Code, string Name, long Price);

    internal sealed record GoodLine(Good Good, long Quantity, bool? IsReturn);

    internal sealed record PaymentLine(string Type, long Value, string? Label);

    internal sealed record SellBody(Guid Id, IReadOnlyList<GoodLine> Goods, IReadOnlyList<PaymentLine> Payments, string? Header);

    internal sealed record ServiceReceiptBody(Guid Id, PaymentLine Payment);

    internal sealed record ReportCreated(Guid Id, long? Serial = null, DateTimeOffset? CreatedAt = null);

    internal sealed record ReceiptState(Guid Id, string Status, string? FiscalCode, string? TaxUrl = null);

    private static string ResolveReceiptUrl(ReceiptState state)
    {
        var raw = state.TaxUrl?.Trim();
        if (!string.IsNullOrEmpty(raw)
            && raw.Length <= 500
            && Uri.TryCreate(raw, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            return raw;
        }

        return $"https://check.checkbox.ua/{state.Id}";
    }

    internal sealed record ShiftStatusResult(string Status, Guid? ShiftId, DateTimeOffset? OpenedAt, decimal? CashBalance = null);

    internal sealed record XReportResult(Guid ReportId, long? Serial, DateTimeOffset CreatedAt, string? Text);

    /// <summary>Pause between status polls. Tests replace it so they do not wait.</summary>
    internal Func<TimeSpan, CancellationToken, Task> Pause { get; init; } = (delay, ct) => Task.Delay(delay, ct);

    public string Name => "checkbox";

    public async Task<IssuedReceipt> IssueAsync(ReceiptDraft draft, CancellationToken ct)
    {
        var token = await SignInAsync(ct);
        await EnsureShiftAsync(token, ct);

        var body = new SellBody(
            draft.Id,
            draft.Goods.Select(g => new GoodLine(new Good(g.Code, g.Name, Kopecks(g.UnitPrice)), g.Quantity * 1000L, draft.IsReturn ? true : null)).ToList(),
            [new PaymentLine(draft.PaymentType, Kopecks(draft.Amount), draft.PaymentType == "CASHLESS" ? "Картка" : null)],
            $"Замовлення {draft.OrderNumber}");

        return await SendAndPollSellAsync(token, draft.Id, body, ct);
    }

    public Task<IssuedReceipt> IssuePosAsync(PosReceiptRequest request, CancellationToken ct) =>
        IssuePosCoreAsync(request, isReturn: false, ct);

    public Task<IssuedReceipt> IssuePosReturnAsync(PosReceiptRequest request, CancellationToken ct) =>
        IssuePosCoreAsync(request, isReturn: true, ct);

    private async Task<IssuedReceipt> IssuePosCoreAsync(PosReceiptRequest request, bool isReturn, CancellationToken ct)
    {
        if (request.Goods.Count == 0)
            throw new InvalidOperationException("Чек має містити щонайменше одну позицію.");
        if (request.Payments.Count is 0 or > 4)
            throw new InvalidOperationException("Чек має містити від 1 до 4 рядків оплати.");

        var token = await SignInAsync(ct);
        await EnsureShiftAsync(token, ct);

        var goods = request.Goods
            .Select(g => new GoodLine(
                new Good(g.Code, g.Name, Kopecks(g.UnitPrice)),
                (long)decimal.Round(g.Quantity * 1000m, 0, MidpointRounding.AwayFromZero),
                isReturn ? true : null))
            .ToList();

        var payments = request.Payments
            .Select(p => new PaymentLine(
                p.Type,
                Kopecks(p.Amount),
                p.Label ?? (p.Type == "CASHLESS" ? "Картка" : null)))
            .ToList();

        var body = new SellBody(request.ReceiptId, goods, payments, request.Header);
        return await SendAndPollSellAsync(token, request.ReceiptId, body, ct);
    }

    public async Task<IssuedReceipt> IssueServiceReceiptAsync(Guid receiptId, decimal signedCashAmount, CancellationToken ct)
    {
        if (signedCashAmount == 0m)
            throw new InvalidOperationException("Сума службової операції не може дорівнювати нулю.");

        var token = await SignInAsync(ct);
        await EnsureShiftAsync(token, ct);

        var body = new ServiceReceiptBody(receiptId, new PaymentLine("CASH", Kopecks(signedCashAmount), null));
        using (var response = await SendAsync(HttpMethod.Post, "/api/v1/receipts/service", token, body, ct, ConflictOnly))
        {
        }

        for (var attempt = 0; attempt < PollAttempts; attempt++)
        {
            using var response = await SendAsync(HttpMethod.Get, $"/api/v1/receipts/{receiptId}", token, null, ct);
            var state = await response.Content.ReadFromJsonAsync<ReceiptState>(Json, ct);
            if (state is { Status: "DONE" })
            {
                return new IssuedReceipt(state.Id.ToString(), state.FiscalCode, ResolveReceiptUrl(state));
            }

            if (state is { Status: "ERROR" or "CANCELLED" })
            {
                throw new InvalidOperationException("Checkbox не зміг провести службовий чек.");
            }

            await Pause(TimeSpan.FromSeconds(2), ct);
        }

        throw new TimeoutException("Checkbox ще не підтвердив службовий чек; спробуйте повторити.");
    }

    public async Task<XReportResult> CreateXReportAsync(CancellationToken ct)
    {
        var token = await SignInAsync(ct);
        var shift = await CurrentShiftAsync(token, ct);
        if (shift is null || shift.Status != "OPENED")
        {
            throw new InvalidOperationException("Для формування X-звіту в Checkbox зміна має бути відкритою.");
        }

        using var response = await SendAsync(HttpMethod.Post, "/api/v1/reports", token, new { }, ct);
        var report = await response.Content.ReadFromJsonAsync<ReportCreated>(Json, ct)
            ?? throw new InvalidOperationException("Checkbox не повернув дані X-звіту.");

        string? text = null;
        try
        {
            using var textResp = await SendAsync(HttpMethod.Get, $"/api/v1/reports/{report.Id}/text?width=42", token, null, ct);
            text = await textResp.Content.ReadAsStringAsync(ct);
        }
        catch
        {
            // Keep report metadata even if plain text formatting is temporarily unavailable.
        }

        return new XReportResult(report.Id, report.Serial, report.CreatedAt ?? _clock.GetUtcNow(), text);
    }

    public async Task<ShiftStatusResult> GetShiftStatusAsync(CancellationToken ct)
    {
        var token = await SignInAsync(ct);
        var shift = await CurrentShiftAsync(token, ct);
        return shift is null
            ? new ShiftStatusResult("CLOSED", null, null, null)
            : new ShiftStatusResult(shift.Status, shift.Id, shift.OpenedAt, shift.Balance?.Balance is { } bal ? bal / 100m : null);
    }

    public async Task<ShiftStatusResult> OpenShiftAsync(CancellationToken ct)
    {
        var token = await SignInAsync(ct);
        var shift = await EnsureShiftAsync(token, ct);
        return new ShiftStatusResult(
            shift?.Status ?? "OPENED",
            shift?.Id,
            shift?.OpenedAt,
            shift?.Balance?.Balance is { } bal ? bal / 100m : null);
    }

    internal async Task<ShiftStatusResult> ScheduleShiftAsync(DateTimeOffset cutoff, bool opening, CancellationToken ct)
    {
        var token = await SignInAsync(ct);
        var shift = await CurrentShiftAsync(token, ct);
        if (shift is { Status: "OPENING" or "CREATED" })
            shift = await WaitForShiftAsync(token, shift, "OPENED", ct);
        if (shift is { Status: "CLOSING" })
            shift = await WaitForShiftAsync(token, shift, "CLOSED", ct);

        var now = _clock.GetUtcNow();
        var local = PoliValko.SharedKernel.KyivTime.ToLocal(now);
        if (now < cutoff || PoliValko.SharedKernel.KyivTime.DateOf(cutoff) != PoliValko.SharedKernel.KyivTime.DateOf(now)
            || (opening ? local.Hour != 5 : local.Hour >= 5))
            throw new InvalidOperationException("Час операції минув.");

        if (shift is { Status: "OPENED" })
        {
            if (shift.OpenedAt is null || shift.OpenedAt > now)
                throw new InvalidOperationException("Не вдалося підтвердити час відкриття.");
            // A sale or another worker may already have opened today's shift.
            if (shift.OpenedAt >= cutoff) return new("OPENED", shift.Id, shift.OpenedAt);
            if (opening) throw new InvalidOperationException("Попередню зміну не закрито.");
            using (await SendAsync(HttpMethod.Post, "/api/v1/shifts/close", token, new { }, ct, ConflictOrNotFound)) { }
            shift = await WaitForShiftAsync(token, shift, "CLOSED", ct);
        }
        if (shift is not null && shift.Status != "CLOSED")
            throw new InvalidOperationException("Невідомий стан зміни.");
        if (!opening) return new("CLOSED", shift?.Id, shift?.OpenedAt);

        var opened = await OpenShiftInternalAsync(token, ct);
        if (opened is not { Status: "OPENED", OpenedAt: { } at } || at < cutoff)
            throw new InvalidOperationException("Checkbox не підтвердив нову зміну.");
        return new("OPENED", opened.Id, at);
    }

    public async Task<ShiftStatusResult> CloseShiftAsync(CancellationToken ct)
    {
        var token = await SignInAsync(ct);
        var shift = await CurrentShiftAsync(token, ct);
        if (shift is null || shift.Status == "CLOSED")
        {
            return new ShiftStatusResult("CLOSED", shift?.Id, shift?.OpenedAt, null);
        }

        if (shift.Status is "OPENING" or "CREATED")
        {
            shift = await WaitForShiftAsync(token, shift, "OPENED", ct);
        }

        if (shift.Status == "OPENED")
        {
            using (await SendAsync(HttpMethod.Post, "/api/v1/shifts/close", token, new { }, ct, ConflictOrNotFound))
            {
            }

            shift = await WaitForShiftAsync(token, shift, "CLOSED", ct);
        }
        else if (shift.Status == "CLOSING")
        {
            shift = await WaitForShiftAsync(token, shift, "CLOSED", ct);
        }

        return new ShiftStatusResult(
            shift.Status,
            shift.Id,
            shift.OpenedAt,
            shift.Balance?.Balance is { } bal ? bal / 100m : null);
    }

    private async Task<IssuedReceipt> SendAndPollSellAsync(string token, Guid receiptId, SellBody body, CancellationToken ct)
    {
        // 409: this receipt id is already known to Checkbox (a retry), so only its state is read below.
        // Any other refusal, 400 included, carries Checkbox's own reason and is reported as it is.
        using (var response = await SendAsync(HttpMethod.Post, "/api/v1/receipts/sell", token, body, ct, ConflictOnly))
        {
        }

        for (var attempt = 0; attempt < PollAttempts; attempt++)
        {
            using var response = await SendAsync(HttpMethod.Get, $"/api/v1/receipts/{receiptId}", token, null, ct);
            var state = await response.Content.ReadFromJsonAsync<ReceiptState>(Json, ct);
            if (state is { Status: "DONE" })
            {
                return new IssuedReceipt(state.Id.ToString(), state.FiscalCode, ResolveReceiptUrl(state));
            }

            if (state is { Status: "ERROR" or "CANCELLED" })
            {
                throw new InvalidOperationException("Checkbox не зміг фіскалізувати чек.");
            }

            await Pause(TimeSpan.FromSeconds(2), ct);
        }

        throw new TimeoutException("Checkbox ще не повернув фіскальний код; спробуємо пізніше.");
    }

    internal sealed record CashRegister(string? FiscalNumber, string? Address);

    /// <summary>Checks the keys: the cashier signs in and the license key opens its cash register. Returns its fiscal number.</summary>
    public async Task<string> CheckAsync(CancellationToken ct)
    {
        var token = await SignInAsync(ct);
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/cash-registers/info", token, null, ct);
        var register = await response.Content.ReadFromJsonAsync<CashRegister>(Json, ct);
        return register?.FiscalNumber ?? "без номера";
    }

    private async Task<CheckboxKeys> KeysAsync(CancellationToken ct) =>
        await credentials.CheckboxAsync(ct)
        ?? throw new InvalidOperationException("Не задано ключі Checkbox: вставте їх у консолі, розділ «Оплата й чеки» → «Каса».");

    private async Task<string> SignInAsync(CancellationToken ct)
    {
        var keys = await KeysAsync(ct);
        using var response = await SendAsync(HttpMethod.Post, "/api/v1/cashier/signin", null, new SignIn(keys.CashierLogin, keys.CashierPassword), ct);
        var token = await response.Content.ReadFromJsonAsync<Token>(Json, ct);
        return token?.AccessToken ?? throw new InvalidOperationException("Checkbox не підтвердив авторизацію касира.");
    }

    private bool IsFresh(Shift shift) =>
        shift.OpenedAt is not { } opened || _clock.GetUtcNow() - opened < MaxShiftAge;

    private async Task<Shift?> EnsureShiftAsync(string token, CancellationToken ct)
    {
        var shift = await CurrentShiftAsync(token, ct);
        if (shift is { Status: "OPENING" or "CREATED" })
        {
            shift = await WaitForShiftAsync(token, shift, "OPENED", ct);
        }

        if (shift is { Status: "OPENED" })
        {
            if (IsFresh(shift))
            {
                return shift;
            }

            using (await SendAsync(HttpMethod.Post, "/api/v1/shifts/close", token, new { }, ct, ConflictOrNotFound))
            {
            }

            await WaitForShiftAsync(token, shift, "CLOSED", ct);
        }
        else if (shift is { Status: "CLOSING" })
        {
            await WaitForShiftAsync(token, shift, "CLOSED", ct);
        }

        return await OpenShiftInternalAsync(token, ct);
    }

    /// <summary>The cashier's shift, or null when none is open (Checkbox answers 404).</summary>
    private async Task<Shift?> CurrentShiftAsync(string token, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/cashier/shift", token, null, ct, NotFoundOnly);
        return response.IsSuccessStatusCode && response.Content.Headers.ContentLength != 0
            ? await response.Content.ReadFromJsonAsync<Shift?>(Json, ct)
            : null;
    }

    private async Task<Shift?> OpenShiftInternalAsync(string token, CancellationToken ct)
    {
        Shift? opened;
        using (var response = await SendAsync(HttpMethod.Post, "/api/v1/shifts", token, new { }, ct, ConflictOnly))
        {
            opened = response.IsSuccessStatusCode && response.Content.Headers.ContentLength != 0
                ? await response.Content.ReadFromJsonAsync<Shift?>(Json, ct)
                : null;
        }

        // 409: a shift is already open or opening; the current one is used.
        opened ??= await CurrentShiftAsync(token, ct);
        if (opened is not null && opened.Status != "OPENED")
        {
            opened = await WaitForShiftAsync(token, opened, "OPENED", ct);
        }

        return opened;
    }

    private async Task<Shift> WaitForShiftAsync(string token, Shift shift, string wanted, CancellationToken ct)
    {
        for (var attempt = 0; attempt < PollAttempts; attempt++)
        {
            using var response = await SendAsync(HttpMethod.Get, $"/api/v1/shifts/{shift.Id}", token, null, ct);
            shift = await response.Content.ReadFromJsonAsync<Shift>(Json, ct)
                ?? throw new InvalidOperationException("Checkbox не повернув стан зміни.");
            if (shift.Status == wanted)
            {
                return shift;
            }

            await Pause(TimeSpan.FromSeconds(2), ct);
        }

        throw new TimeoutException(wanted == "CLOSED"
            ? "Checkbox ще не закрив зміну; спробуйте пізніше."
            : "Checkbox ще не відкрив зміну; спробуйте пізніше.");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, object? body, CancellationToken ct, HttpStatusCode[]? allowed = null)
    {
        var keys = await KeysAsync(ct);
        using var request = new HttpRequestMessage(method, $"{options.Value.Checkbox.BaseUrl.TrimEnd('/')}{path}");
        request.Headers.Add("X-Client-Name", "PoliValko");
        request.Headers.Add("X-Client-Version", "1.0");
        request.Headers.Add("X-License-Key", keys.LicenseKey);

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        }

        var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode && allowed?.Contains(response.StatusCode) != true)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            response.Dispose();
            logger?.LogWarning("Checkbox {Method} {Path} returned {Status}: {Body}", method.Method, path, (int)response.StatusCode, Truncate(text, 2000));
            throw new HttpRequestException(DescribeError(response.StatusCode, text));
        }

        return response;
    }

    private static string DescribeError(HttpStatusCode status, string body)
    {
        var reason = ExtractMessage(body);
        return reason is null
            ? $"Checkbox відхилив запит (код {(int)status}). Спробуйте ще раз або перевірте налаштування каси."
            : $"Checkbox відхилив запит (код {(int)status}): {reason}";
    }

    private static string? ExtractMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String)
            {
                var text = message.GetString()?.Trim();
                return string.IsNullOrEmpty(text) ? null : Truncate(text, 300);
            }
        }
        catch (JsonException)
        {
            // Not JSON: the raw body stays in the log only.
        }

        return null;
    }

    private static string Truncate(string text, int max) => text.Length > max ? text[..max] : text;

    private static long Kopecks(decimal amount) => (long)decimal.Round(amount * 100, 0, MidpointRounding.AwayFromZero);
}
