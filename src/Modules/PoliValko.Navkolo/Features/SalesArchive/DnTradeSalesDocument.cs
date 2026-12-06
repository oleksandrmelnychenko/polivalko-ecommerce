using System.Globalization;
using System.Text.Json;

namespace PoliValko.Navkolo.Features.SalesArchive;

internal enum DnTradeSalesKind { Unknown, Other, Invoice, Receipt, Return }

internal sealed record DnTradeSalesLine(string? ProviderId, string? Code, string? Sku, string Name, decimal Quantity, decimal Total);

internal sealed record DnTradeSalesDocument(string Account, string Id, string? ParentId, DateOnly Day, DnTradeSalesKind Kind,
    IReadOnlyList<DnTradeSalesLine> Lines)
{
    // DNTrade /invoices/list enum and Invoice.products schema.
    // https://api.dntrade.com.ua/docs/swagger.json
    internal static DnTradeSalesDocument? Read(DnTradeArchiveRecord row, DateOnly day, out bool incomplete) =>
        ReadFromPayload(row.SourceAccount, row.SourceId, row.DocumentType, row.Status, row.Currency, row.ParentSourceId, row.Payload, day, out incomplete);

    internal static DnTradeSalesDocument? ReadDocument(string sourceAccount, string sourceId, string? documentType,
        string? status, string? currency, string? parentRef, string detailsJson, DateOnly day, out bool incomplete) =>
        ReadFromPayload(sourceAccount, sourceId, documentType, status, currency, parentRef, detailsJson, day, out incomplete);

    private static DnTradeSalesDocument? ReadFromPayload(string sourceAccount, string sourceId, string? documentType,
        string? status, string? rowCurrency, string? parentSourceId, string payload, DateOnly day, out bool incomplete)
    {
        incomplete = false;
        using var json = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 48 });
        var root = json.RootElement;
        JsonElement envelopeRaw = default;
        var hasEnvelope = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("raw", out envelopeRaw) && envelopeRaw.ValueKind == JsonValueKind.Object;
        var envelope = hasEnvelope ? root : default;
        var raw = hasEnvelope ? envelopeRaw : root;

        var code = hasEnvelope ? KindOf(Text(envelope, "providerTypeCode")) : DnTradeSalesKind.Unknown;
        var normalized = KindOf(documentType);
        var provider = KindOf(Text(raw, "type"));
        var kind = code != DnTradeSalesKind.Unknown ? code : normalized != DnTradeSalesKind.Unknown ? normalized : provider;
        if (kind == DnTradeSalesKind.Other) return null;

        var providerStatus = Normalize(Text(raw, "status"));
        var normalizedStatus = Normalize(status);
        var requestedStatus = hasEnvelope ? Normalize(Text(envelope, "requestedStatus")) : string.Empty;
        if (IsInactive(providerStatus) || IsInactive(normalizedStatus) || IsInactive(requestedStatus)) return null;

        var currency = Text(raw, "currency_iso");
        if ((rowCurrency is not null && !IsHryvnia(rowCurrency)) || (currency is not null && !IsHryvnia(currency)))
        {
            incomplete = true;
            return null;
        }

        var products = Property(raw, "products");
        if (kind == DnTradeSalesKind.Unknown || Conflicts(kind, normalized) || Conflicts(kind, provider) ||
            (!IsActive(providerStatus) && !IsActive(normalizedStatus) && !IsActive(requestedStatus)) ||
            (currency is null && rowCurrency is null) || products.ValueKind != JsonValueKind.Array || products.GetArrayLength() == 0)
        {
            incomplete = true;
            return null;
        }

        var lines = new List<DnTradeSalesLine>();
        foreach (var item in products.EnumerateArray())
        {
            var line = ReadLine(item, kind == DnTradeSalesKind.Return);
            if (line is null) incomplete = true;
            else lines.Add(line);
        }

        var parentProp = Property(raw, "parent_document");
        var rawParent = parentProp.ValueKind == JsonValueKind.Object
            ? Text(parentProp, "external_id") ?? Text(parentProp, "id")
            : Text(raw, "parent_document");

        return lines.Count == 0 ? null : new(sourceAccount, Identifier(Text(raw, "external_id")) ?? sourceId,
            Identifier(rawParent) ?? Identifier(parentSourceId), day, kind, lines);
    }

    private static DnTradeSalesLine? ReadLine(JsonElement item, bool isReturn)
    {
        var product = Property(item, "product");
        var id = Guid.TryParse(Text(product, "id"), out var guid) && guid != Guid.Empty ? guid.ToString() : null;
        var code = Text(product, "code", 100);
        var sku = Text(product, "sku", 100);
        if ((id is null && code is null && sku is null) || !TryDecimal(item, "quantity", out var quantity) ||
            !TryDecimal(item, "total", out var total) || quantity == 0 || (!isReturn && (quantity < 0 || total < 0)))
        {
            return null;
        }

        return new DnTradeSalesLine(id, code, sku, Text(product, "title", 500) ?? sku ?? code ?? id!,
            decimal.Abs(quantity), decimal.Abs(total));
    }

    private static DnTradeSalesKind KindOf(string? type) => Normalize(type) switch
    {
        "3" or "out" or "sale" or "salesinvoice" or "outgoinginvoice" or "видаткованакладна" => DnTradeSalesKind.Invoice,
        "6" or "cash" or "receipt" or "salereceipt" or "salebyreceipt" or "продажпочеку" or "продажапочеку" => DnTradeSalesKind.Receipt,
        "7" or "back" or "return" or "customerreturn" or "поверненнятовару" => DnTradeSalesKind.Return,
        "1" or "2" or "4" or "5" or "8" or "9" or "10" or "11" or "12" or "13" or "14" or "15" or "16" or "17" or "18"
            or "start" or "in" or "comming" or "move" or "inventarization" or "backfromprovider" or "correct" or "order"
            or "paymentinvoice" or "purchaseinvoice" or "incominginvoice" or "stockreceipt" or "stocktransfer" or "writeoff"
            or "employeesale" or "inventory" or "employeereturn" or "supplierreturn" or "purchaseorder" or "onlineorder"
            or "рахунокнаоплату" or "прихіднанакладна" or "прибуткованакладна" or "оприбуткуваннятоварів" or "переміщеннятоварів"
            or "списаннятовару" or "продажтоваруврахунокзарплати" or "продажатоваруврахунокзарплати" or "інвентаризаціятоварів"
            or "поверненнявідспівробітника" or "поверненнятоварівпостачальнику" or "оприбуткуваннятоварівзвиробництва"
            or "коригуваннязалишківнаскладах" or "розфасовкатоварівзвиробництва" or "звітвиробничоїзміни" or "замовленнятовару"
            or "онлайнзамовлення"
            => DnTradeSalesKind.Other,
        _ => DnTradeSalesKind.Unknown,
    };

    private static bool Conflicts(DnTradeSalesKind kind, DnTradeSalesKind other) =>
        other == DnTradeSalesKind.Other || (other != DnTradeSalesKind.Unknown &&
            (kind == DnTradeSalesKind.Return) != (other == DnTradeSalesKind.Return));

    private static string Normalize(string? value) => value is null ? string.Empty :
        value.Any(char.IsLetter) ? string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant() : value.Trim();

    private static bool IsActive(string value) => value is "active" or "posted" or "активний" or "активна";

    private static bool IsInactive(string value) => value is "deactivated" or "deleted" or "inactive" or "draft"
        or "cancelled" or "canceled" or "видалений" or "видалена" or "деактивований" or "деактивована" or "чернетка";

    private static bool IsHryvnia(string value) => value.Trim().Equals("UAH", StringComparison.OrdinalIgnoreCase) || value.Trim() == "980";

    private static string? Identifier(string? value) => value == "0" || Guid.TryParse(value, out var id) && id == Guid.Empty ? null : value;

    private static bool TryDecimal(JsonElement source, string name, out decimal value) =>
        // The archive accepts lossless decimals. Limit unusable magnitudes before summing business values.
        decimal.TryParse(Text(source, name, 48), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
        value is >= -1_000_000_000_000_000m and <= 1_000_000_000_000_000m;

    private static JsonElement Property(JsonElement source, string name) =>
        source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement source, string name, int maxLength = 200)
    {
        var value = Property(source, name);
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
        return text is { Length: > 0 } && text.Length <= maxLength && !text.Any(char.IsControl) ? text : null;
    }
}
