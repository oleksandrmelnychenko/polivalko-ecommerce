using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PoliValko.Fiscal.Configuration;
using PoliValko.Fiscal.Contracts;
using PoliValko.Fiscal.Jobs;
using PoliValko.Fiscal.Features.Settings;
using PoliValko.Fiscal.Integrations.Checkbox;
using PoliValko.Fiscal.Integrations.Providers;

namespace PoliValko.UnitTests.Fiscal;

public sealed class CheckboxFiscalProviderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid ReceiptId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid ShiftId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid NewShiftId = Guid.Parse("33333333-3333-4333-8333-333333333333");

    private const string SignIn = "POST /api/v1/cashier/signin";
    private const string CurrentShift = "GET /api/v1/cashier/shift";
    private const string OpenShift = "POST /api/v1/shifts";
    private const string CloseShift = "POST /api/v1/shifts/close";
    private const string Sell = "POST /api/v1/receipts/sell";
    private const string ServiceReceipt = "POST /api/v1/receipts/service";
    private const string CreateReport = "POST /api/v1/reports";
    private static readonly string ReceiptState = $"GET /api/v1/receipts/{ReceiptId}";

    private static string ShiftState(Guid id) => $"GET /api/v1/shifts/{id}";

    private static string Shift(Guid id, string status, DateTimeOffset? openedAt = null) =>
        openedAt is null
            ? $$"""{"id":"{{id}}","status":"{{status}}"}"""
            : $$"""{"id":"{{id}}","status":"{{status}}","opened_at":"{{openedAt:O}}"}""";

    private static string Receipt(string status, string? fiscalCode = null) =>
        $$"""{"id":"{{ReceiptId}}","status":"{{status}}","fiscal_code":{{(fiscalCode is null ? "null" : $"\"{fiscalCode}\"")}}}""";

    private static readonly (HttpStatusCode, string) Token = (HttpStatusCode.OK, """{"access_token":"cashier-token"}""");

    private static ReceiptDraft Draft(bool isReturn = false) =>
        new(ReceiptId, "PV-100", isReturn, [new ReceiptGood("SKU-1", "Секатор", 50.25m, 2)], "CASHLESS", 100.50m);

    private static CheckboxFiscalProvider Provider(ScriptedHandler handler, DateTimeOffset? clock = null) =>
        new(new HttpClient(handler), Options.Create(new FiscalOptions()),
            new FixedCheckboxCredentials(new CheckboxKeys("license", "cashier", "password")), new FixedClock(clock ?? Now))
        {
            Pause = (_, _) => Task.CompletedTask,
        };

    [Fact]
    public async Task Sale_and_return_are_sent_in_kopecks_with_the_return_flag()
    {
        foreach (var isReturn in new[] { false, true })
        {
            var handler = new ScriptedHandler()
                .On(SignIn, Token)
                .On(CurrentShift, (HttpStatusCode.OK, Shift(ShiftId, "OPENED", Now.AddHours(-1))))
                .On(Sell, (HttpStatusCode.Created, "{}"))
                .On(ReceiptState, (HttpStatusCode.OK, Receipt("CREATED")), (HttpStatusCode.OK, Receipt("DONE", "FC-1")));

            var issued = await Provider(handler).IssueAsync(Draft(isReturn), Ct);

            issued.FiscalCode.ShouldBe("FC-1");
            issued.ProviderReceiptId.ShouldBe(ReceiptId.ToString());
            handler.Requests.ShouldBe([SignIn, CurrentShift, Sell, ReceiptState, ReceiptState]);

            using var body = JsonDocument.Parse(handler.Bodies[Sell]);
            var root = body.RootElement;
            root.GetProperty("header").GetString().ShouldBe("Замовлення PV-100");
            var line = root.GetProperty("goods")[0];
            line.GetProperty("good").GetProperty("price").GetInt64().ShouldBe(5025);
            line.GetProperty("quantity").GetInt32().ShouldBe(2000);
            (line.TryGetProperty("is_return", out var flag) && flag.GetBoolean()).ShouldBe(isReturn);
            var payment = root.GetProperty("payments")[0];
            payment.GetProperty("type").GetString().ShouldBe("CASHLESS");
            payment.GetProperty("value").GetInt64().ShouldBe(10050);
            payment.GetProperty("label").GetString().ShouldBe("Картка");
        }
    }

    [Fact]
    public async Task A_receipt_id_Checkbox_already_knows_is_not_issued_twice_but_its_state_is_read()
    {
        var handler = new ScriptedHandler()
            .On(SignIn, Token)
            .On(CurrentShift, (HttpStatusCode.OK, Shift(ShiftId, "OPENED", Now.AddHours(-1))))
            .On(Sell, (HttpStatusCode.Conflict, """{"message":"Receipt exists"}"""))
            .On(ReceiptState, (HttpStatusCode.OK, Receipt("DONE", "FC-9")));

        var issued = await Provider(handler).IssueAsync(Draft(), Ct);

        issued.FiscalCode.ShouldBe("FC-9");
        handler.Requests.ShouldBe([SignIn, CurrentShift, Sell, ReceiptState]);
    }

    [Fact]
    public async Task A_rejected_receipt_reports_Checkbox_reason_at_once_instead_of_polling()
    {
        var handler = new ScriptedHandler()
            .On(SignIn, Token)
            .On(CurrentShift, (HttpStatusCode.OK, Shift(ShiftId, "OPENED", Now.AddHours(-1))))
            .On(Sell, (HttpStatusCode.BadRequest, """{"message":"Зміну не відкрито"}"""));

        var error = await Should.ThrowAsync<HttpRequestException>(() => Provider(handler).IssueAsync(Draft(), Ct));

        error.Message.ShouldContain("400");
        error.Message.ShouldContain("Зміну не відкрито");
        handler.Requests.ShouldNotContain(ReceiptState);
    }

    [Fact]
    public async Task Without_an_open_shift_a_new_one_is_opened_and_awaited_before_the_receipt()
    {
        var handler = new ScriptedHandler()
            .On(SignIn, Token)
            .On(CurrentShift, (HttpStatusCode.NotFound, """{"message":"No shift"}"""))
            .On(OpenShift, (HttpStatusCode.Accepted, Shift(ShiftId, "CREATED")))
            .On(ShiftState(ShiftId), (HttpStatusCode.OK, Shift(ShiftId, "OPENING")), (HttpStatusCode.OK, Shift(ShiftId, "OPENED", Now)))
            .On(Sell, (HttpStatusCode.Created, "{}"))
            .On(ReceiptState, (HttpStatusCode.OK, Receipt("DONE", "FC-2")));

        await Provider(handler).IssueAsync(Draft(), Ct);

        handler.Requests.ShouldBe([SignIn, CurrentShift, OpenShift, ShiftState(ShiftId), ShiftState(ShiftId), Sell, ReceiptState]);
    }

    [Fact]
    public async Task A_shift_older_than_a_day_is_closed_and_replaced_before_the_receipt()
    {
        var handler = new ScriptedHandler()
            .On(SignIn, Token)
            .On(CurrentShift, (HttpStatusCode.OK, Shift(ShiftId, "OPENED", Now.AddHours(-25))))
            .On(CloseShift, (HttpStatusCode.Accepted, Shift(ShiftId, "CLOSING")))
            .On(ShiftState(ShiftId), (HttpStatusCode.OK, Shift(ShiftId, "CLOSING")), (HttpStatusCode.OK, Shift(ShiftId, "CLOSED")))
            .On(OpenShift, (HttpStatusCode.Accepted, Shift(NewShiftId, "OPENED", Now)))
            .On(Sell, (HttpStatusCode.Created, "{}"))
            .On(ReceiptState, (HttpStatusCode.OK, Receipt("DONE", "FC-3")));

        var issued = await Provider(handler).IssueAsync(Draft(), Ct);

        issued.FiscalCode.ShouldBe("FC-3");
        handler.Requests.ShouldBe([SignIn, CurrentShift, CloseShift, ShiftState(ShiftId), ShiftState(ShiftId), OpenShift, Sell, ReceiptState]);
    }

    [Fact]
    public async Task Service_receipt_sends_signed_cash_kopecks_for_deposit_and_withdrawal()
    {
        foreach (var signedAmount in new[] { 250.50m, -120.25m })
        {
            var handler = new ScriptedHandler()
                .On(SignIn, Token)
                .On(CurrentShift, (HttpStatusCode.OK, Shift(ShiftId, "OPENED", Now.AddHours(-1))))
                .On(ServiceReceipt, (HttpStatusCode.Created, "{}"))
                .On(ReceiptState, (HttpStatusCode.OK, Receipt("DONE", "SVC-1")));

            var issued = await Provider(handler).IssueServiceReceiptAsync(ReceiptId, signedAmount, Ct);

            issued.FiscalCode.ShouldBe("SVC-1");
            handler.Requests.ShouldBe([SignIn, CurrentShift, ServiceReceipt, ReceiptState]);

            using var body = JsonDocument.Parse(handler.Bodies[ServiceReceipt]);
            body.RootElement.GetProperty("id").GetGuid().ShouldBe(ReceiptId);
            var payment = body.RootElement.GetProperty("payment");
            payment.GetProperty("type").GetString().ShouldBe("CASH");
            payment.GetProperty("value").GetInt64().ShouldBe((long)(signedAmount * 100m));
        }
    }

    [Fact]
    public async Task X_report_requires_open_shift_and_fetches_serial_and_plain_text()
    {
        var reportId = Guid.Parse("44444444-4444-4444-8444-444444444444");
        var reportTextRoute = $"GET /api/v1/reports/{reportId}/text";
        var handler = new ScriptedHandler()
            .On(SignIn, Token)
            .On(CurrentShift, (HttpStatusCode.OK, Shift(ShiftId, "OPENED", Now.AddHours(-1))))
            .On(CreateReport, (HttpStatusCode.Created, $$"""{"id":"{{reportId}}","serial":42,"created_at":"{{Now:O}}"}"""))
            .On(reportTextRoute, (HttpStatusCode.OK, "=== X-ЗВІТ #42 ==="));

        var report = await Provider(handler).CreateXReportAsync(Ct);

        report.ReportId.ShouldBe(reportId);
        report.Serial.ShouldBe(42);
        report.Text.ShouldBe("=== X-ЗВІТ #42 ===");
        handler.Requests.ShouldBe([SignIn, CurrentShift, CreateReport, reportTextRoute]);

        var closedHandler = new ScriptedHandler()
            .On(SignIn, Token)
            .On(CurrentShift, (HttpStatusCode.NotFound, """{"message":"No shift"}"""));
        await Should.ThrowAsync<InvalidOperationException>(() => Provider(closedHandler).CreateXReportAsync(Ct));
    }

    [Fact]
    public async Task Pos_receipt_supports_up_to_four_payment_lines_including_certificate_and_postpaid()
    {
        var handler = new ScriptedHandler()
            .On(SignIn, Token)
            .On(CurrentShift, (HttpStatusCode.OK, Shift(ShiftId, "OPENED", Now.AddHours(-1))))
            .On(Sell, (HttpStatusCode.Created, "{}"))
            .On(ReceiptState, (HttpStatusCode.OK, Receipt("DONE", "FC-4PAY")));

        var req = new PosReceiptRequest(
            ReceiptId,
            "Чек POS-4PAY",
            [new PosReceiptGood("SKU-1", "Добриво", 1m, 1000m)],
            [
                new PosReceiptPayment("CASH", 200m, "Готівка"),
                new PosReceiptPayment("CASHLESS", 300m, "Картка"),
                new PosReceiptPayment("CASHLESS", 400m, "Подарунковий сертифікат"),
                new PosReceiptPayment("CASHLESS", 100m, "Післяплата (борг)"),
            ]);

        var issued = await Provider(handler).IssuePosAsync(req, Ct);
        issued.FiscalCode.ShouldBe("FC-4PAY");

        using var body = JsonDocument.Parse(handler.Bodies[Sell]);
        var payments = body.RootElement.GetProperty("payments");
        payments.GetArrayLength().ShouldBe(4);
        payments[0].GetProperty("value").GetInt64().ShouldBe(20000);
        payments[2].GetProperty("label").GetString().ShouldBe("Подарунковий сертифікат");
        payments[3].GetProperty("label").GetString().ShouldBe("Післяплата (борг)");
    }

    [Theory]
    [InlineData("2026-12-13T23:59:00Z", "None")]
    [InlineData("2026-12-14T00:00:00Z", "Close")]
    [InlineData("2026-12-14T02:59:00Z", "Close")]
    [InlineData("2026-12-14T03:00:00Z", "Open")]
    [InlineData("2026-12-14T04:00:00Z", "None")]
    [InlineData("2026-07-10T23:00:00Z", "Close")]
    [InlineData("2026-07-11T02:00:00Z", "Open")]
    public void Store_shift_uses_Kyiv_time_and_persisted_progress(string utc, string expected)
    {
        var now = DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture);
        var today = PoliValko.SharedKernel.KyivTime.DateOf(now);
        StoreShiftWorker.Due(now, null).ToString().ShouldBe(expected);
        StoreShiftWorker.Due(now, new(today, true)).ShouldBe(StoreShiftWorker.Operation.None);
        StoreShiftWorker.Due(now, new(today, false)).ToString().ShouldBe(expected == "Open" ? "Open" : "None");
    }

    [Fact]
    public void Only_the_owners_unique_active_retail_register_is_selected()
    {
        var target = new PosRegisterInfo(Guid.NewGuid(), StoreShiftWorker.StoreOwner, null, "Магазин", false, true, true, true, null);
        var site = target with { Id = Guid.NewGuid(), IsEcommerce = true };
        var other = target with { Id = Guid.NewGuid(), OrgId = Guid.NewGuid() };
        StoreShiftWorker.SelectRegister([site, other, target]).ShouldBe(target);
        StoreShiftWorker.SelectRegister([site, other]).ShouldBeNull();
        StoreShiftWorker.SelectRegister([target, target with { Id = Guid.NewGuid() }]).ShouldBeNull();
        StoreShiftWorker.SelectRegister([target with { ActiveInPos = false }]).ShouldBeNull();
    }

    [Fact]
    public async Task Nightly_close_and_open_are_separate_and_a_new_shift_is_not_closed()
    {
        var cutoff = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        var morning = cutoff.AddHours(3);
        var close = new ScriptedHandler().On(SignIn, Token)
            .On(CurrentShift, (HttpStatusCode.OK, Shift(ShiftId, "OPENED", cutoff.AddHours(-21))))
            .On(CloseShift, (HttpStatusCode.Accepted, Shift(ShiftId, "CLOSING")))
            .On(ShiftState(ShiftId), (HttpStatusCode.OK, Shift(ShiftId, "CLOSED")));
        (await Provider(close, cutoff).ScheduleShiftAsync(cutoff, false, Ct)).Status.ShouldBe("CLOSED");
        close.Requests.ShouldBe([SignIn, CurrentShift, CloseShift, ShiftState(ShiftId)]);

        var open = new ScriptedHandler().On(SignIn, Token).On(CurrentShift, (HttpStatusCode.NotFound, ""))
            .On(OpenShift, (HttpStatusCode.Accepted, Shift(NewShiftId, "OPENED", morning)));
        (await Provider(open, morning).ScheduleShiftAsync(cutoff, true, Ct)).ShiftId.ShouldBe(NewShiftId);
        open.Requests.ShouldBe([SignIn, CurrentShift, OpenShift]);

        foreach (var opening in new[] { false, true })
        {
            var retry = new ScriptedHandler().On(SignIn, Token)
                .On(CurrentShift, (HttpStatusCode.OK, Shift(NewShiftId, "OPENED", cutoff.AddMinutes(1))));
            (await Provider(retry, opening ? morning : cutoff.AddMinutes(3)).ScheduleShiftAsync(cutoff, opening, Ct))
                .ShiftId.ShouldBe(NewShiftId);
            retry.Requests.ShouldBe([SignIn, CurrentShift]);
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Answers each "METHOD /path" from its script; the last scripted answer repeats.</summary>
    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Queue<(HttpStatusCode Status, string Body)>> _script = [];

        public List<string> Requests { get; } = [];

        public Dictionary<string, string> Bodies { get; } = [];

        public ScriptedHandler On(string route, params (HttpStatusCode Status, string Body)[] answers)
        {
            _script[route] = new Queue<(HttpStatusCode, string)>(answers);
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var route = $"{request.Method} {request.RequestUri!.AbsolutePath}";
            Requests.Add(route);
            if (request.Content is not null)
            {
                Bodies[route] = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            if (!_script.TryGetValue(route, out var queue))
            {
                throw new InvalidOperationException($"Unexpected request {route}");
            }

            var (status, body) = queue.Count > 1 ? queue.Dequeue() : queue.Peek();
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
