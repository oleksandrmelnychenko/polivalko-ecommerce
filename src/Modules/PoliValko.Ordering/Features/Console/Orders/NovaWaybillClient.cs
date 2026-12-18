using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PoliValko.Ordering.Domain;

namespace PoliValko.Ordering.Features.Console.Orders;

internal sealed partial class NovaWaybillClient(HttpClient http, IConfiguration configuration, TimeProvider time)
{
    private readonly IConfiguration sender = configuration.GetSection("NovaSender");
    private static readonly JsonSerializerOptions Wire = new();
    private string? apiKey = string.IsNullOrWhiteSpace(configuration["NovaSender:Key"])
        ? configuration["NOVAPOSHTA_SENDER_API_KEY"] : configuration["NovaSender:Key"];
    public bool Ready => !string.IsNullOrWhiteSpace(apiKey);
    internal bool ExplicitSender => !string.IsNullOrWhiteSpace(sender["Phone"])
        && new[] { "City", "Warehouse", "Party", "Contact" }.All(k => Guid.TryParse(sender[k], out _));

    private async Task<JsonElement?> CallAsync(string model, string method, object properties, CancellationToken ct)
    {
        var rows = await QueryAsync(model, method, properties, ct);
        if (rows is null) return null;
        if (rows.Value.GetArrayLength() != 1) throw new InvalidDataException();
        return rows.Value[0];
    }

    private async Task<JsonElement?> QueryAsync(string model, string method, object properties, CancellationToken ct, bool diagnose = false)
    {
        using var response = await http.PostAsJsonAsync("", new
        {
            apiKey, modelName = model, calledMethod = method, methodProperties = properties,
        }, Wire, ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("success", out var success))
            throw new InvalidDataException();
        if (success.ValueKind == JsonValueKind.False)
        {
            if (diagnose) throw new NovaCheckException(CarrierError(body, apiKey));
            return null;
        }
        if (success.ValueKind != JsonValueKind.True || !body.TryGetProperty("data", out var rows)
            || rows.ValueKind != JsonValueKind.Array) throw new InvalidDataException("response");
        return rows;
    }

    public async Task<string?> CreateAsync(Order order, WaybillRequest box, decimal cod, Action beforeSave, CancellationToken ct)
    {
        var origin = await ResolveAsync(ct, requireControl: cod > 0);
        var warehouse = await CallAsync("Address", "getWarehouses", new { Ref = order.WarehouseRef }, ct);
        if (warehouse is null || warehouse.Value.GetProperty("Ref").GetString() != order.WarehouseRef) return null;
        var city = warehouse.Value.GetProperty("CityRef").GetString();
        var phone = string.Concat((order.RecipientPhone ?? order.CustomerPhone).Where(char.IsAsciiDigit));
        if (phone.Length == 10) phone = "38" + phone;
        var recipient = await CallAsync("Counterparty", "save", new
        {
            CounterpartyProperty = "Recipient", CounterpartyType = "PrivatePerson", CityRef = city,
            box.FirstName, box.LastName, MiddleName = box.MiddleName?.Trim() ?? "", Phone = phone, Email = "",
        }, ct);
        if (recipient is null) return null;
        var weight = box.Weight.ToString(CultureInfo.InvariantCulture);
        var today = TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"));
        var document = new Dictionary<string, object?>
        {
            ["PayerType"] = "Recipient", ["PaymentMethod"] = "Cash", ["ServiceType"] = "WarehouseWarehouse",
            ["CargoType"] = "Parcel", ["SeatsAmount"] = "1", ["Weight"] = weight,
            ["OptionsSeat"] = new[] { new { weight, volumetricLength = box.Length, volumetricWidth = box.Width, volumetricHeight = box.Height } },
            ["Description"] = box.Description, ["Cost"] = decimal.Ceiling(order.Total).ToString(CultureInfo.InvariantCulture),
            ["DateTime"] = today.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            ["InfoRegClientBarcodes"] = order.Number, ["CitySender"] = origin.City, ["Sender"] = origin.Party,
            ["SenderAddress"] = origin.Warehouse, ["ContactSender"] = origin.Contact, ["SendersPhone"] = origin.Phone,
            ["CityRecipient"] = city, ["Recipient"] = recipient.Value.GetProperty("Ref").GetString(),
            ["RecipientAddress"] = order.WarehouseRef, ["RecipientsPhone"] = phone,
            ["ContactRecipient"] = recipient.Value.GetProperty("ContactPerson").GetProperty("data")[0].GetProperty("Ref").GetString(),
        };
        if (cod > 0)
            document["AfterpaymentOnGoodsCost"] = cod.ToString("0.##", CultureInfo.InvariantCulture);
        beforeSave();
        var saved = await CallAsync("InternetDocument", "save", document, ct);
        if (saved is null) return null;
        if (!saved.Value.TryGetProperty("IntDocNumber", out var number) || string.IsNullOrWhiteSpace(number.ToString()))
            throw new InvalidDataException();
        return number.ToString();
    }
}
