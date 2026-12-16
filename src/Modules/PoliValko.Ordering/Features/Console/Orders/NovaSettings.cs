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

    internal async Task<List<SenderChoice>> ChoicesAsync(CancellationToken ct)
    {
        var parties = await QueryAsync("CounterpartyGeneral", "getCounterparties",
            new { CounterpartyProperty = "Sender", Page = "1" }, ct) ?? throw new InvalidDataException("key");
        if (parties.GetArrayLength() > 20) throw new InvalidDataException("limit");
        var result = new List<SenderChoice>();
        var business = false;
        var enabled = false;
        foreach (var p in parties.EnumerateArray())
        {
            if (!IsBusiness(p)) continue;
            business = true;
            var party = Reference(p);
            var options = await CallAsync("CounterpartyGeneral", "getCounterpartyOptions", new { Ref = party }, ct);
            if (options is null || Field(options.Value, "CanAfterpaymentOnGoodsCost").ToLowerInvariant() is not ("1" or "true")) continue;
            enabled = true;
            var contacts = await QueryAsync("CounterpartyGeneral", "getCounterpartyContactPersons",
                new { Ref = party, Page = "1" }, ct) ?? throw new InvalidDataException("contacts");
            foreach (var c in contacts.EnumerateArray())
            {
                var contact = Reference(c);
                var name = Field(c, "Description");
                if (name.Length == 0) name = $"{Field(c, "LastName")} {Field(c, "FirstName")}".Trim();
                foreach (var phone in Phones(c).Distinct())
                {
                    var id = $"{party}/{contact}/{Fingerprint(name, phone)}";
                    var label = $"{Field(p, "Description")} · {name} · …{phone[^4..]}";
                    result.Add(new(new(id, label), party, contact, phone));
                }
            }
        }
        if (!business) throw new InvalidDataException("business");
        if (!enabled) throw new InvalidDataException("control");
        if (result.Count == 0) throw new InvalidDataException("contacts");
        return result.DistinctBy(x => x.Option.Id).ToList();
    }

    internal async Task<NovaConfiguration> VerifyAsync(string? id, string? warehouse, CancellationToken ct)
    {
        if (!Guid.TryParse(warehouse, out var branch)) throw new InvalidDataException("branch");
        var choice = (await ChoicesAsync(ct)).SingleOrDefault(x => x.Option.Id == id)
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
                return Results.Ok((await client.ChoicesAsync(timeout.Token)).Select(c => c.Option).ToArray());
            var value = await client.VerifyAsync(request.SenderId, request.WarehouseRef, timeout.Token);
            audit.Record("settings.nova_sender_updated", "NovaSender", null,
                new { value.Origin.Party, value.Origin.Warehouse, keyChanged = !string.IsNullOrWhiteSpace(request.ApiKey) });
            await settings.SaveAsync(value, http.User.StaffName(), ct);
            return Results.Ok(Status(value, true));
        }
        catch (Exception e) when (e is InvalidDataException or HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException)
        {
            var detail = (e is InvalidDataException ? e.Message : "") switch
            {
                "key" => "Перевірте API-ключ бізнес-кабінету Нової пошти.",
                "business" => "Не знайдено ФОП або компанію. Перевірте, чи ключ створено в бізнес-кабінеті.",
                "control" => "У відправників немає підтвердженого права на «Контроль оплати» NovaPay.",
                "contacts" => "Додайте контактну особу з телефоном у кабінеті Нової пошти.",
                "sender" => "Контакт змінився. Перевірте підключення повторно.",
                "branch" => "Виберіть чинне відділення для відправлення, не поштомат.",
                "limit" => "Забагато відправників для автоматичної перевірки.",
                _ => "Нова пошта не підтвердила дані. Повторіть перевірку пізніше.",
            };
            return Problems.Create(422, "nova.settings", "Перевірка Нової пошти", detail);
        }
    }
}
