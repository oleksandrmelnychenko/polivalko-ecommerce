using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PoliValko.Ordering.Features.Console.Orders;

internal sealed record NovaSender(string City, string Warehouse, string Party, string Contact, string Phone);

internal sealed partial class NovaWaybillClient
{
    // Pin the approved business contact without storing a clear-text name or phone in source.
    private const string ContactFingerprint = "41715C11789EFDD97FE7C408A7A30D78366E3AD55AAED3AE89ABBA34AFB5CA58";

    private static string Field(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) ? value.ToString().Trim() : "";

    private static string Letters(string value) => string.Concat(value.Where(char.IsLetter)).ToUpperInvariant();

    private static string Reference(JsonElement row, string key = "Ref") =>
        Guid.TryParse(Field(row, key), out var id) && id != Guid.Empty ? id.ToString() : throw new InvalidDataException("ref");

    internal static string Fingerprint(string name, string phone) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"Polivalko/NP/v1|{Letters(name)}|{phone}")));

    private static string PersonName(JsonElement row)
    {
        var name = Letters(Field(row, "Description"));
        if (name.Length == 0)
            name = Letters(Field(row, "LastName") + Field(row, "FirstName") + Field(row, "MiddleName"));
        foreach (var prefix in new[] { "ФІЗИЧНАОСОБАПІДПРИЄМЕЦЬ", "ФОП" })
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal)) return name[prefix.Length..];
            if (name.EndsWith(prefix, StringComparison.Ordinal)) return name[..^prefix.Length];
        }
        return name;
    }

    private static IEnumerable<string> Phones(JsonElement row)
    {
        foreach (var key in new[] { "Phones", "Phone" })
        {
            if (!row.TryGetProperty(key, out var field)) continue;
            var values = field.ValueKind == JsonValueKind.Array
                ? field.EnumerateArray().Select(p => p.ToString())
                : field.ToString().Split([',', ';']);
            foreach (var value in values)
            {
                var digits = string.Concat(value.Where(char.IsAsciiDigit));
                if (digits.Length == 10) digits = "38" + digits;
                if (digits.Length == 12 && digits.StartsWith("380", StringComparison.Ordinal)) yield return digits;
            }
        }
    }

    private static bool IsBusiness(JsonElement party)
    {
        var form = Letters(Field(party, "OwnershipFormDescription"));
        var name = Letters(Field(party, "Description"));
        return form is "ФОП" or "ФІЗИЧНАОСОБАПІДПРИЄМЕЦЬ" || name.Length > 0 && name != PersonName(party)
            || Field(party, "CounterpartyType") == "Organization";
    }

    internal async Task<NovaSender> ResolveAsync(CancellationToken ct, string fingerprint = ContactFingerprint)
    {
        if (configured is not null)
            return (await VerifyAsync(configured.SenderId, configured.Origin.Warehouse, ct)).Origin;
        if (ExplicitSender) return new(sender["City"]!, sender["Warehouse"]!, sender["Party"]!, sender["Contact"]!, sender["Phone"]!);
        var offices = await QueryAsync("Address", "getWarehouses", new { CityName = "Буча", WarehouseId = "1" }, ct)
            ?? throw new InvalidDataException("warehouse-request");
        var selected = offices.EnumerateArray().Where(w => Field(w, "Number") == "1"
            && Field(w, "CityDescription").Equals("Буча", StringComparison.OrdinalIgnoreCase)
            && Field(w, "Description").StartsWith("Відділення", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (selected.Length != 1) throw new InvalidDataException("warehouse-match");
        var office = selected[0];

        var parties = await QueryAsync("CounterpartyGeneral", "getCounterparties",
            new { CounterpartyProperty = "Sender", Page = "1" }, ct) ?? throw new InvalidDataException("senders-request");
        var matches = new HashSet<NovaSender>();
        if (parties.GetArrayLength() == 0) throw new InvalidDataException("empty-sender-list");
        if (parties.GetArrayLength() > 10) throw new InvalidDataException("sender-limit");
        var businesses = 0;
        var enabled = 0;
        var privateOnly = true;
        var names = 0;
        foreach (var party in parties.EnumerateArray())
        {
            var name = PersonName(party);
            var type = Field(party, "CounterpartyType");
            var business = IsBusiness(party);
            if (type != "PrivatePerson") privateOnly = false;
            if (name.Length == 0) continue;
            var partyRef = Reference(party);
            var options = await CallAsync("CounterpartyGeneral", "getCounterpartyOptions", new { Ref = partyRef }, ct)
                ?? throw new InvalidDataException("options-request");
            if (business) businesses++;
            if (Field(options, "CanAfterpaymentOnGoodsCost").ToLowerInvariant() is not ("true" or "1")) continue;
            if (!business) throw new InvalidDataException("unverified-ownership");
            enabled++;
            var contacts = await QueryAsync("CounterpartyGeneral", "getCounterpartyContactPersons",
                new { Ref = partyRef, Page = "1" }, ct) ?? throw new InvalidDataException("contacts-request");
            foreach (var contact in contacts.EnumerateArray())
            {
                if (PersonName(contact) != name) continue;
                names++;
                foreach (var phone in Phones(contact))
                    if (Fingerprint(name, phone) == fingerprint)
                        matches.Add(new(Reference(office, "CityRef"), Reference(office), partyRef, Reference(contact), phone));
            }
        }
        if (matches.Count != 1)
            throw new InvalidDataException(businesses == 0 ? (privateOnly ? "private-profile-only" : "business")
                : enabled == 0 ? "control-disabled" : names == 0 ? "name" : matches.Count == 0 ? "phone" : "ambiguous");
        return matches.Single();
    }
}

// Read-only check on API startup. Never create a contact or a waybill here.
internal sealed class NovaSenderCheck(IServiceScopeFactory scopes, ILogger<NovaSenderCheck> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            await using var scope = scopes.CreateAsyncScope();
            var carrier = scope.ServiceProvider.GetRequiredService<NovaWaybillClient>();
            var settings = scope.ServiceProvider.GetRequiredService<NovaSettings>();
            var saved = await settings.LoadAsync(timeout.Token);
            if (saved != null || !carrier.Ready || carrier.ExplicitSender) return;
            await carrier.ResolveAsync(timeout.Token);
            logger.LogInformation("NovaSenderCheck verified branch, business, payment control and contact");
        }
        catch (Exception ex)
        {
            logger.LogWarning("NovaSenderCheck failed at {Stage}", ex is InvalidDataException ? ex.Message : ex.GetType().Name);
        }
    }
}
