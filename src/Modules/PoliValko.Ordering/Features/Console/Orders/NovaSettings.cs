using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Web;
using PoliValko.Ordering.Contracts;

namespace PoliValko.Ordering.Features.Console.Orders;

public sealed record NovaSenderRequest(string? ApiKey, string? SenderId = null, string? WarehouseRef = null);
public sealed record NovaSenderOption(string Id, string Label);
public sealed record NovaSenderReport(string Name, bool Business, NovaSenderOption[] Contacts, string? ContactIssue,
    bool? PaymentControl, string? ControlIssue);
internal sealed class NovaCheckException(string message) : Exception(message);
public sealed record NovaSenderStatus(bool HasKey, string? Sender, string? Branch, string? WarehouseRef);
internal sealed record NovaConfiguration(string Key, NovaSender Origin, string SenderId, string Label, string Branch);
internal sealed record SenderChoice(NovaSenderOption Option, string Party, string Contact, string Phone);

internal sealed class NovaSettings(ISettingsStore store, IDataProtectionProvider provider) : INovaRegistryKey
{
    private const string Setting = "shipping.nova.sender";
    private readonly IDataProtector protector = provider.CreateProtector("PoliValko.NovaSender.v1");
    private Task<NovaConfiguration?>? snapshot;

    public Task<NovaConfiguration?> LoadAsync(CancellationToken ct) => snapshot ??= ReadAsync(ct);

    private async Task<NovaConfiguration?> ReadAsync(CancellationToken ct)
    {
        var data = await store.GetAsync<string>(Setting, ct, useCache: false);
        return data is null ? null : JsonSerializer.Deserialize<NovaConfiguration>(protector.Unprotect(data))
            ?? throw new CryptographicException();
    }

    public async Task<string?> RegistryKeyAsync(CancellationToken ct) => (await LoadAsync(ct))?.Key;

    public Task SaveAsync(NovaConfiguration config, string staff, CancellationToken ct) =>
        store.SaveAsync(Setting, protector.Protect(JsonSerializer.Serialize(config)), staff, ct);
}

internal sealed partial class NovaWaybillClient
{
    private NovaConfiguration? configured;

    internal void Configure(NovaConfiguration? config, string? replacement = null)
    {
        configured = config;
        apiKey = string.IsNullOrWhiteSpace(replacement) ? config?.Key ?? apiKey : replacement.Trim();
    }

    private static string CarrierError(JsonElement body, string? key)
    {
        static string First(JsonElement body, string field) =>
            body.TryGetProperty(field, out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0
                && list[0].ValueKind is JsonValueKind.String or JsonValueKind.Number ? list[0].ToString().Trim() : "";
        var message = First(body, "translatedErrors");
        if (message.Length == 0) message = First(body, "errors");
        var code = First(body, "errorCodes");
        if (code.Length > 0) message = $"[{code}] {message}";
        if (message.Length == 0) return "Нова пошта відхилила запит без пояснення.";
        if (!string.IsNullOrEmpty(key)) message = message.Replace(key, "***", StringComparison.OrdinalIgnoreCase);
        return message[..Math.Min(200, message.Length)];
    }

    private async Task<JsonElement> ReadDirectoryAsync(string method, object parameters, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            return await QueryAsync("CounterpartyGeneral", method, parameters, timeout.Token, diagnose: true)
                ?? throw new InvalidDataException();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or JsonException or InvalidDataException or OperationCanceledException)
        {
            throw new NovaCheckException(ex switch
            {
                HttpRequestException { StatusCode: { } status } => $"Нова пошта повернула HTTP {(int)status}.",
                HttpRequestException => "Немає зв’язку з Новою поштою.",
                OperationCanceledException => "Нова пошта не відповіла вчасно.",
                _ => "Нова пошта повернула неочікуваний формат даних.",
            });
        }
    }

    private async Task<(bool? Enabled, string? Issue)> PaymentControlAsync(string party, CancellationToken ct)
    {
        try
        {
            var rows = await ReadDirectoryAsync("getCounterpartyOptions", new { Ref = party }, ct);
            if (rows.GetArrayLength() != 1 || rows[0].ValueKind != JsonValueKind.Object)
                return (null, "Нова пошта не повернула однозначної відповіді про послуги.");
            return Field(rows[0], "CanAfterpaymentOnGoodsCost").ToLowerInvariant() switch
            {
                "true" or "1" => (true, null),
                "false" or "0" => (false, null),
                _ => (null, "У відповіді немає однозначного значення CanAfterpaymentOnGoodsCost."),
            };
        }
        catch (NovaCheckException ex) { return (null, ex.Message); }
    }

    private async Task RequireControlAsync(string party, CancellationToken ct)
    {
        var control = await PaymentControlAsync(party, ct);
        if (control.Enabled != true)
            throw new NovaCheckException(control.Enabled == false
                ? "Для відправника вимкнено «Контроль оплати» NovaPay. ТТН із післяплатою не створено."
                : $"Не вдалося підтвердити «Контроль оплати» NovaPay. {control.Issue}");
    }

    private async Task<JsonElement> SendersAsync(CancellationToken ct)
    {
        var parties = await ReadDirectoryAsync("getCounterparties", new { CounterpartyProperty = "Sender", Page = "1" }, ct);
        if (parties.GetArrayLength() > 20) throw new InvalidDataException("limit");
        return parties;
    }

    private async Task<List<SenderChoice>> ContactsAsync(JsonElement p, CancellationToken ct)
    {
        var party = Reference(p);
        var contacts = await ReadDirectoryAsync("getCounterpartyContactPersons", new { Ref = party, Page = "1" }, ct);
        var result = new List<SenderChoice>();
        foreach (var c in contacts.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object || !Guid.TryParse(Field(c, "Ref"), out var reference) || reference == Guid.Empty) continue;
            var contact = reference.ToString();
            var name = Field(c, "Description");
            if (name.Length == 0) name = $"{Field(c, "LastName")} {Field(c, "FirstName")}".Trim();
            foreach (var phone in Phones(c).Distinct())
            {
                var id = $"{party}/{contact}/{Fingerprint(name, phone)}";
                var label = $"{Field(p, "Description")} · {name} · …{phone[^4..]}";
                result.Add(new(new(id, label), party, contact, phone));
            }
        }
        return result.DistinctBy(x => x.Option.Id).ToList();
    }

    internal async Task<List<NovaSenderReport>> CheckAsync(CancellationToken ct)
    {
        var result = new List<NovaSenderReport>();
        var parties = await SendersAsync(ct);
        foreach (var p in parties.EnumerateArray())
        {
            var name = Field(p, "Description");
            if (!IsBusiness(p))
            {
                result.Add(new(name, false, [], "Для ТТН магазину виберіть ФОП або компанію.", null, null));
                continue;
            }
            var control = await PaymentControlAsync(Reference(p), ct);
            List<SenderChoice> contacts = [];
            string? issue = null;
            try
            {
                contacts = await ContactsAsync(p, ct);
                if (contacts.Count == 0) issue = "Немає контактної особи з доступним телефоном.";
            }
            catch (NovaCheckException ex) { issue = ex.Message; }
            result.Add(new(name, true, contacts.Select(c => c.Option).ToArray(), issue, control.Enabled, control.Issue));
        }
        return result;
    }

    internal async Task<NovaConfiguration> VerifyAsync(string? id, string? warehouse, CancellationToken ct)
    {
        if (!Guid.TryParse(warehouse, out var branch)) throw new InvalidDataException("branch");
        var senders = await SendersAsync(ct);
        var selected = senders.EnumerateArray().FirstOrDefault(p => IsBusiness(p) &&
            id?.StartsWith(Reference(p) + "/", StringComparison.Ordinal) == true);
        if (selected.ValueKind != JsonValueKind.Object) throw new InvalidDataException("sender");
        var choice = (await ContactsAsync(selected, ct)).SingleOrDefault(x => x.Option.Id == id)
            ?? throw new InvalidDataException("sender");
        var office = await CallAsync("Address", "getWarehouses", new { Ref = branch }, ct);
        if (office is not { } row || Reference(row) != branch.ToString()
            || !Field(row, "Description").StartsWith("Відділення", StringComparison.OrdinalIgnoreCase)
            || Field(row, "WarehouseStatus").ToLowerInvariant() is "closed" or "inactive")
            throw new InvalidDataException("branch");
        var origin = new NovaSender(Reference(row, "CityRef"), Reference(row), choice.Party, choice.Contact, choice.Phone);
        return new(apiKey!, origin, choice.Option.Id, choice.Option.Label, $"{Field(row, "CityDescription")} · {Field(row, "Description")}");
    }
}

internal static class NovaSettingsEndpoints
{
    private static NovaSenderStatus Status(NovaConfiguration? config, bool ready) =>
        new(ready, config?.Label, config?.Branch, config?.Origin.Warehouse);

    public static async Task<NovaSenderStatus> GetAsync(NovaSettings settings, NovaWaybillClient client, CancellationToken ct)
    {
        var config = await settings.LoadAsync(ct);
        return Status(config, config != null || client.Ready);
    }

    public static async Task<IResult> RunAsync(NovaSenderRequest request, NovaSettings settings, NovaWaybillClient client,
        HttpContext http, IAuditLog audit, CancellationToken ct)
    {
        try
        {
            if (request.ApiKey is { Length: > 256 } || request.ApiKey?.Trim().Any(c => c < 33 || c > 126) == true)
                throw new InvalidDataException("key");
            client.Configure(await settings.LoadAsync(ct), request.ApiKey);
            if (!client.Ready) throw new InvalidDataException("key");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            if (HttpMethods.IsPost(http.Request.Method))
                return Results.Ok(await client.CheckAsync(timeout.Token));
            var value = await client.VerifyAsync(request.SenderId, request.WarehouseRef, timeout.Token);
            audit.Record("settings.nova_sender_updated", "NovaSender", null,
                new { value.Origin.Party, value.Origin.Warehouse, keyChanged = !string.IsNullOrWhiteSpace(request.ApiKey) });
            await settings.SaveAsync(value, http.User.StaffName(), ct);
            return Results.Ok(Status(value, true));
        }
        catch (NovaCheckException ex)
        {
            return Problems.Create(422, "nova.settings", "Перевірка Нової пошти", ex.Message);
        }
        catch (Exception e) when (e is InvalidDataException or HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException)
        {
            var detail = (e is InvalidDataException ? e.Message : "") switch
            {
                "key" => "Перевірте API-ключ бізнес-кабінету Нової пошти.",
                "sender" => "Контакт змінився. Перевірте підключення повторно.",
                "branch" => "Виберіть чинне відділення для відправлення, не поштомат.",
                "limit" => "Забагато відправників для автоматичної перевірки.",
                _ => "Нова пошта не підтвердила дані. Повторіть перевірку пізніше.",
            };
            return Problems.Create(422, "nova.settings", "Перевірка Нової пошти", detail);
        }
    }
}
