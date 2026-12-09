using System.Globalization;
using System.Text.Json;
using PoliValko.SharedKernel;

namespace PoliValko.Console.Features.Reports;

internal static partial class GetSalesReport
{
    internal static ParsedAccountingDoc? ClassifyAndParseAccountingDoc(AccountingDocRow row)
    {
        var isNative = IsNativeAccount(row.SourceAccount);

        string? rawKind = null;
        string? rawStatus = null;
        string? rawCurrency = null;
        string? providerTypeCode = null;
        string? requestedStatus = null;
        string? parentDocType = null;
        string? detailsPartnerRef = null;
        string? detailsPartnerTitle = null;
        decimal? detailsTotal = null;

        decimal cashAmount = 0m;
        decimal cardAmount = 0m;
        decimal bankAmount = 0m;
        string? explicitPaymentMethod = null;
        decimal discountAmount = 0m;
        Guid? posOrderId = null;
        DateTimeOffset? createdAt = null;
        int? localClockHour = null;
        List<ParsedDocLine> lines = [];

        JsonDocument? parsedJson = null;
        JsonElement raw = default;
        var hasRaw = false;

        if (!string.IsNullOrWhiteSpace(row.DetailsJson))
        {
            try
            {
                parsedJson = JsonDocument.Parse(row.DetailsJson);
                var root = parsedJson.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("raw", out var rawEl) && rawEl.ValueKind == JsonValueKind.Object)
                    {
                        providerTypeCode = TryReadText(root, "providerTypeCode");
                        requestedStatus = TryReadText(root, "requestedStatus");
                        raw = rawEl;
                    }
                    else
                    {
                        raw = root;
                    }

                    hasRaw = true;
                    rawKind = TryReadText(raw, "type");
                    rawStatus = TryReadText(raw, "status");
                    rawCurrency = TryReadText(raw, "currency_iso");
                    detailsTotal = TryReadDecimalProperty(raw, "total");

                    if (raw.TryGetProperty("parent_document", out var parentEl) && parentEl.ValueKind == JsonValueKind.Object)
                    {
                        parentDocType = TryReadText(parentEl, "type");
                    }

                    if (raw.TryGetProperty("partner", out var partnerEl) && partnerEl.ValueKind == JsonValueKind.Object)
                    {
                        detailsPartnerRef = TryReadText(partnerEl, "external_id") ?? TryReadText(partnerEl, "id");
                        detailsPartnerTitle = TryReadText(partnerEl, "title") ?? TryReadText(partnerEl, "name");
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed JSON details; header metadata remains usable.
            }
        }

        using (parsedJson)
        {
            if (!IsStatusAllowed(isNative, row.Status, rawStatus, requestedStatus))
            {
                return null;
            }

            if (!IsCurrencyHryvnia(row.Currency, rawCurrency))
            {
                return null;
            }

            var category = ClassifyDocumentCategory(isNative, row.EntityType, row.Kind, rawKind, providerTypeCode, row.HasParentInvoice);
            if (category == AccountingDocCategory.None)
            {
                return null;
            }

            var resolvedTotal = row.Total ?? detailsTotal;
            if (resolvedTotal is null || decimal.Abs(resolvedTotal.Value) > MaxReasonableAmount)
            {
                return null;
            }

            var total = decimal.Abs(resolvedTotal.Value);
            var isReturn = category == AccountingDocCategory.Return;
            var isOriginPos = string.Equals(row.Origin, "pos", StringComparison.OrdinalIgnoreCase);
            var isPos = isOriginPos
                || category == AccountingDocCategory.Receipt
                || (isReturn && (row.HasParentReceipt || IsReceiptKindToken(row.ParentKind) || IsReceiptKindToken(parentDocType)));

            if (hasRaw)
            {
                if (raw.TryGetProperty("pos", out var posEl) && posEl.ValueKind == JsonValueKind.Object)
                {
                    if (posEl.TryGetProperty("cashAmount", out var ca) && TryReadDecimal(ca, out var cashVal))
                        cashAmount = Math.Max(0m, cashVal);
                    if (posEl.TryGetProperty("cardAmount", out var cd) && TryReadDecimal(cd, out var cardVal))
                        cardAmount = Math.Max(0m, cardVal);
                    if (posEl.TryGetProperty("discountAmount", out var da) && TryReadDecimal(da, out var discVal))
                        discountAmount = Math.Max(0m, discVal);
                    if (posEl.TryGetProperty("orderId", out var oid)
                        && oid.ValueKind == JsonValueKind.String
                        && Guid.TryParse(oid.GetString(), out var parsedOrderId)
                        && parsedOrderId != Guid.Empty)
                    {
                        posOrderId = parsedOrderId;
                    }

                    if (posEl.TryGetProperty("createdAt", out var cat)
                        && cat.ValueKind == JsonValueKind.String
                        && TryParseInstantTimestamp(cat.GetString(), out var parsedCreatedAt))
                    {
                        createdAt = parsedCreatedAt;
                    }
                }

                if (cashAmount == 0m && cardAmount == 0m && bankAmount == 0m)
                {
                    ExtractDocumentPayments(raw, isPos, out cashAmount, out cardAmount, out bankAmount, out explicitPaymentMethod);
                }
            }

            if (isReturn && isPos
                && cashAmount == 0m && cardAmount == 0m && bankAmount == 0m
                && explicitPaymentMethod is null
                && !string.IsNullOrWhiteSpace(row.ParentDetailsJson))
            {
                explicitPaymentMethod = ResolveParentReceiptPaymentMethod(row.ParentDetailsJson);
            }

            if (hasRaw)
            {

                if (createdAt is null)
                {
                    var rootCreatedAt = TryReadText(raw, "createdAt") ?? TryReadText(raw, "created_at");
                    if (!string.IsNullOrEmpty(rootCreatedAt))
                    {
                        ParseDocumentDateStamp(rootCreatedAt, isNative, out createdAt, out localClockHour);
                    }
                }

                if (createdAt is null && localClockHour is null)
                {
                    var dateStamp = TryReadText(raw, "date")
                        ?? TryReadText(raw, "document_date")
                        ?? TryReadText(raw, "created_at")
                        ?? TryReadText(raw, "createdAt");
                    if (!string.IsNullOrEmpty(dateStamp))
                    {
                        ParseDocumentDateStamp(dateStamp, isNative, out createdAt, out localClockHour);
                    }
                }

                if (TryGetLinesArray(raw, out var linesEl))
                {
                    var lineDiscounts = 0m;
                    foreach (var item in linesEl.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        if (discountAmount == 0m
                            && item.TryGetProperty("discount_total", out var dtEl)
                            && TryReadDecimal(dtEl, out var lineDisc)
                            && lineDisc > 0m)
                        {
                            lineDiscounts += lineDisc;
                        }
                        var parsedLine = ParseDocumentLine(item, isNative, isReturn);
                        if (parsedLine is not null)
                        {
                            lines.Add(parsedLine);
                        }
                    }

                    if (discountAmount == 0m && lineDiscounts > 0m)
                    {
                        discountAmount = Math.Round(lineDiscounts, 2, MidpointRounding.AwayFromZero);
                    }
                }
            }

            var partnerRef = !string.IsNullOrWhiteSpace(row.PartnerRef) ? row.PartnerRef : (detailsPartnerRef ?? string.Empty);
            var partnerTitle = !string.IsNullOrWhiteSpace(row.PartnerTitle) ? row.PartnerTitle : (detailsPartnerTitle ?? string.Empty);

            return new ParsedAccountingDoc(
                row.Id,
                row.SourceAccount,
                category,
                isReturn,
                isPos,
                row.Day,
                total,
                row.PartnerId,
                partnerRef,
                partnerTitle,
                cashAmount,
                cardAmount,
                bankAmount,
                explicitPaymentMethod,
                discountAmount,
                posOrderId,
                createdAt,
                localClockHour,
                lines);
        }
    }

    private static bool IsStatusAllowed(bool isNative, string? headerStatus, string? bodyStatus, string? requestedStatus)
    {
        var header = NormalizeStatus(headerStatus);
        if (isNative)
        {
            return header == "posted";
        }

        var body = NormalizeStatus(bodyStatus);
        var requested = NormalizeStatus(requestedStatus);

        if (InactiveStatuses.Contains(header) || InactiveStatuses.Contains(body) || InactiveStatuses.Contains(requested))
        {
            return false;
        }

        return ActiveStatuses.Contains(header) || ActiveStatuses.Contains(body) || ActiveStatuses.Contains(requested);
    }

    private static bool IsCurrencyHryvnia(string? headerCurrency, string? bodyCurrency)
    {
        var header = NormalizeIdentifier(headerCurrency);
        var body = NormalizeIdentifier(bodyCurrency);

        if (!string.IsNullOrEmpty(header) && header is not ("uah" or "980"))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(body) && body is not ("uah" or "980"))
        {
            return false;
        }

        return true;
    }

    private static AccountingDocCategory ClassifyDocumentCategory(
        bool isNative,
        string entityType,
        string? headerKind,
        string? rawKind,
        string? providerTypeCode,
        bool hasParentInvoice)
    {
        if (isNative)
        {
            if (string.Equals(entityType, "invoice", StringComparison.OrdinalIgnoreCase))
            {
                return string.Equals(headerKind?.Trim(), "out", StringComparison.OrdinalIgnoreCase)
                    ? AccountingDocCategory.Sale
                    : AccountingDocCategory.None;
            }

            if (string.Equals(entityType, "customerReturn", StringComparison.OrdinalIgnoreCase))
            {
                return AccountingDocCategory.Return;
            }

            if (string.Equals(entityType, "receipt", StringComparison.OrdinalIgnoreCase))
            {
                var kindNorm = NormalizeKind(headerKind);
                return !hasParentInvoice
                    && (string.IsNullOrEmpty(kindNorm) || kindNorm is "out" or "sale" || ReceiptKinds.Contains(kindNorm))
                    ? AccountingDocCategory.Receipt
                    : AccountingDocCategory.None;
            }

            return AccountingDocCategory.None;
        }

        if (string.Equals(entityType, "receipt", StringComparison.OrdinalIgnoreCase))
        {
            if (hasParentInvoice)
            {
                return AccountingDocCategory.None;
            }

            var kindNorm = NormalizeKind(headerKind);
            var rawNorm = NormalizeKind(rawKind);
            if (OtherDocumentKinds.Contains(kindNorm) || OtherDocumentKinds.Contains(rawNorm)
                || ReturnKinds.Contains(kindNorm) || ReturnKinds.Contains(rawNorm))
            {
                return AccountingDocCategory.None;
            }

            return ReceiptKinds.Contains(kindNorm) || ReceiptKinds.Contains(rawNorm)
                ? AccountingDocCategory.Receipt
                : AccountingDocCategory.None;
        }

        if (string.Equals(entityType, "customerReturn", StringComparison.OrdinalIgnoreCase))
        {
            var codeNorm = NormalizeKind(providerTypeCode);
            var kindNorm = NormalizeKind(headerKind);
            var rawNorm = NormalizeKind(rawKind);
            if (OtherDocumentKinds.Contains(codeNorm) || OtherDocumentKinds.Contains(kindNorm) || OtherDocumentKinds.Contains(rawNorm))
            {
                return AccountingDocCategory.None;
            }

            return AccountingDocCategory.Return;
        }

        if (string.Equals(entityType, "invoice", StringComparison.OrdinalIgnoreCase))
        {
            var codeNorm = NormalizeKind(providerTypeCode);
            if (!string.IsNullOrEmpty(codeNorm) && codeNorm.All(char.IsAsciiDigit) && codeNorm is not ("3" or "7"))
            {
                return AccountingDocCategory.None;
            }

            var kindNorm = NormalizeKind(headerKind);
            var rawNorm = NormalizeKind(rawKind);
            if (OtherDocumentKinds.Contains(codeNorm) || OtherDocumentKinds.Contains(kindNorm) || OtherDocumentKinds.Contains(rawNorm))
            {
                return AccountingDocCategory.None;
            }

            var matched = new List<AccountingDocCategory>(3);
            foreach (var token in new[] { codeNorm, kindNorm, rawNorm })
            {
                if (string.IsNullOrEmpty(token)) continue;
                if (SaleKinds.Contains(token)) matched.Add(AccountingDocCategory.Sale);
                else if (ReturnKinds.Contains(token)) matched.Add(AccountingDocCategory.Return);
                else if (ReceiptKinds.Contains(token)) matched.Add(AccountingDocCategory.Receipt);
            }

            if (matched.Count == 0)
            {
                return AccountingDocCategory.None;
            }

            var hasReturn = matched.Contains(AccountingDocCategory.Return);
            if (hasReturn && matched.Distinct().Count() > 1)
            {
                return AccountingDocCategory.None;
            }

            // Receipts are counted only from entity_type='receipt' (matching business-analytics dashboard.py).
            if (matched[0] == AccountingDocCategory.Receipt)
            {
                return AccountingDocCategory.None;
            }

            return matched[0];
        }

        return AccountingDocCategory.None;
    }

    private static void ExtractDocumentPayments(
        JsonElement raw,
        bool isPos,
        out decimal cashAmount,
        out decimal cardAmount,
        out decimal bankAmount,
        out string? explicitMethod)
    {
        cashAmount = 0m;
        cardAmount = 0m;
        bankAmount = 0m;
        explicitMethod = null;

        cashAmount = FirstPositiveDecimal(raw, "cashAmount", "cash_amount", "cash_sum", "cashSum", "sum_cash", "cash");
        cardAmount = FirstPositiveDecimal(raw, "cardAmount", "card_amount", "card_sum", "cardSum", "sum_card",
            "non_cash_sum", "non_cash", "cashless_sum", "cashless", "terminal_sum", "card", "terminal");
        bankAmount = FirstPositiveDecimal(raw, "bankAmount", "bank_amount", "bank_sum", "bankSum", "iban_sum");

        if (cashAmount > 0m || cardAmount > 0m || bankAmount > 0m)
        {
            return;
        }

        if (raw.TryGetProperty("payments", out var paymentsEl) && paymentsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in paymentsEl.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var amount = FirstPositiveDecimal(entry, "amount", "sum", "value", "total");
                if (amount <= 0m) continue;

                var typeText = ExtractPaymentTypeText(entry);
                var mapped = MapExternalPaymentType(typeText, isPos);
                if (mapped == "cash") cashAmount += amount;
                else if (mapped == "card_pos") cardAmount += amount;
                else if (mapped == "bank_transfer") bankAmount += amount;
            }

            if (cashAmount > 0m || cardAmount > 0m || bankAmount > 0m)
            {
                return;
            }
        }

        var singleType = ExtractPaymentTypeText(raw);
        if (!string.IsNullOrEmpty(singleType))
        {
            explicitMethod = MapExternalPaymentType(singleType, isPos);
        }
    }

    private static string? ResolveParentReceiptPaymentMethod(string parentDetailsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(parentDetailsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var raw = root.TryGetProperty("raw", out var rawEl) && rawEl.ValueKind == JsonValueKind.Object ? rawEl : root;

            ExtractDocumentPayments(raw, isPos: true, out var cash, out var card, out var bank, out var explicitMethod);
            if (cash > 0m && card == 0m && bank == 0m) return "cash";
            if (card > 0m && cash == 0m && bank == 0m) return "card_pos";
            if (bank > 0m && cash == 0m && card == 0m) return "bank_transfer";
            if (cash == 0m && card == 0m && bank == 0m) return explicitMethod;
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ExtractPaymentTypeText(JsonElement obj)
    {
        foreach (var prop in new[] { "payment_type", "paymentType", "payment_method", "paymentMethod", "pay_type", "payType", "method", "type" })
        {
            if (prop == "type" && !obj.TryGetProperty("amount", out _) && !obj.TryGetProperty("sum", out _))
            {
                continue;
            }

            if (!obj.TryGetProperty(prop, out var el)) continue;
            if (el.ValueKind == JsonValueKind.String)
            {
                var text = el.GetString()?.Trim();
                if (!string.IsNullOrEmpty(text)) return text;
            }
            else if (el.ValueKind == JsonValueKind.Object)
            {
                var nested = TryReadText(el, "code") ?? TryReadText(el, "type") ?? TryReadText(el, "title") ?? TryReadText(el, "name");
                if (!string.IsNullOrEmpty(nested)) return nested;
            }
        }

        return null;
    }

    internal static string? MapExternalPaymentType(string? rawType, bool isPos)
    {
        if (string.IsNullOrWhiteSpace(rawType)) return null;
        var norm = rawType.Trim().ToLowerInvariant();
        var compact = NormalizeKind(norm);

        // Check cashless ("безготівк...") before cash ("готівк...") since the Ukrainian word contains the root.
        if (compact is "cashless" or "noncash" or "безготівка" or "безготівковий"
            || norm.Contains("безготівк", StringComparison.Ordinal))
        {
            return isPos ? "card_pos" : "bank_transfer";
        }

        if (compact is "cash" or "cashpayment" or "нал" or "наличные" or "готівка" or "готівкою" or "готівковий"
            || norm.Contains("готівк", StringComparison.Ordinal))
        {
            return "cash";
        }

        if (compact is "card" or "cardpos" or "pos" or "terminal" or "acquiring" or "карта" or "картка" or "карткою" or "термінал"
            || norm.Contains("карт", StringComparison.Ordinal)
            || norm.Contains("термінал", StringComparison.Ordinal)
            || norm.Contains("еквайр", StringComparison.Ordinal))
        {
            return "card_pos";
        }

        if (compact is "bank" or "banktransfer" or "iban" or "wire" or "рахунок" or "переказ" or "безнал"
            || norm.Contains("iban", StringComparison.Ordinal)
            || norm.Contains("рахунок", StringComparison.Ordinal)
            || norm.Contains("переказ", StringComparison.Ordinal)
            || norm.Contains("р/р", StringComparison.Ordinal))
        {
            return "bank_transfer";
        }

        return null;
    }

    private static bool TryGetLinesArray(JsonElement raw, out JsonElement linesEl)
    {
        if (raw.TryGetProperty("products", out linesEl) && linesEl.ValueKind == JsonValueKind.Array)
        {
            return true;
        }

        if (raw.TryGetProperty("items", out linesEl) && linesEl.ValueKind == JsonValueKind.Array)
        {
            return true;
        }

        linesEl = default;
        return false;
    }

    private static ParsedDocLine? ParseDocumentLine(JsonElement item, bool isNative, bool isReturn)
    {
        var catalogProductId = Guid.Empty;
        var externalId = string.Empty;
        var code = string.Empty;
        var sku = string.Empty;
        var name = string.Empty;

        if (item.TryGetProperty("product", out var prodEl) && prodEl.ValueKind == JsonValueKind.Object)
        {
            var rawId = TryReadText(prodEl, "id") ?? TryReadText(prodEl, "external_id");
            if (!string.IsNullOrEmpty(rawId))
            {
                if (isNative && Guid.TryParse(rawId, out var parsedPid) && parsedPid != Guid.Empty)
                {
                    catalogProductId = parsedPid;
                }
                else if (NormalizeIdentifier(rawId).Length > 0)
                {
                    externalId = rawId;
                }
            }

            code = TryReadText(prodEl, "code") ?? string.Empty;
            sku = TryReadText(prodEl, "sku") ?? string.Empty;
            name = TryReadText(prodEl, "title") ?? TryReadText(prodEl, "name") ?? string.Empty;
        }
        else
        {
            var rawId = TryReadText(item, "product_id") ?? TryReadText(item, "productId");
            if (!string.IsNullOrEmpty(rawId))
            {
                if (isNative && Guid.TryParse(rawId, out var parsedPid) && parsedPid != Guid.Empty)
                {
                    catalogProductId = parsedPid;
                }
                else if (NormalizeIdentifier(rawId).Length > 0)
                {
                    externalId = rawId;
                }
            }

            code = TryReadText(item, "code") ?? string.Empty;
            sku = TryReadText(item, "sku") ?? string.Empty;
            name = TryReadText(item, "title") ?? TryReadText(item, "name") ?? string.Empty;
        }

        decimal parsedQty = 0m;
        var hasQty = (item.TryGetProperty("quantity", out var qtyEl) && TryReadDecimal(qtyEl, out parsedQty))
            || (item.TryGetProperty("qty", out var qtyAltEl) && TryReadDecimal(qtyAltEl, out parsedQty));
        if (!hasQty)
        {
            parsedQty = 0m;
        }

        decimal parsedTotal = 0m;
        var hasTotal = (item.TryGetProperty("total", out var totalEl) && TryReadDecimal(totalEl, out parsedTotal))
            || (item.TryGetProperty("amount", out var amountEl) && TryReadDecimal(amountEl, out parsedTotal));
        if (!hasTotal)
        {
            if (item.TryGetProperty("price", out var priceEl) && TryReadDecimal(priceEl, out var parsedPrice))
            {
                parsedTotal = decimal.Round(parsedQty * parsedPrice, 2, MidpointRounding.AwayFromZero);
            }
            else
            {
                parsedTotal = 0m;
            }
        }

        if (decimal.Abs(parsedQty) > MaxReasonableAmount || decimal.Abs(parsedTotal) > MaxReasonableAmount)
        {
            return null;
        }

        if (isReturn)
        {
            parsedQty = decimal.Abs(parsedQty);
            parsedTotal = decimal.Abs(parsedTotal);
        }
        else if (parsedQty < 0m || parsedTotal < 0m)
        {
            return null;
        }

        if (string.IsNullOrEmpty(name))
        {
            name = !string.IsNullOrEmpty(sku) ? sku : !string.IsNullOrEmpty(code) ? code : externalId;
        }

        return new ParsedDocLine(catalogProductId, externalId, code, sku, name, parsedQty, parsedTotal);
    }

    internal static void AllocateDocumentPayments(
        ParsedAccountingDoc doc,
        bool isReturn,
        Dictionary<Guid, (decimal Cash, decimal Bank, decimal Card)> wholesalePayments,
        Dictionary<string, PaymentAccumulator> paymentMethods)
    {
        var sign = isReturn ? -1m : 1m;
        if (doc.IsPos)
        {
            if (doc.CashAmount > 0m || doc.CardAmount > 0m || doc.BankAmount > 0m)
            {
                // DNTrade stores cash tendered BEFORE customer change; allocate non-cash tenders first,
                // then cap cash to the remaining receipt total so change never produces negative "other".
                var remaining = doc.Total;
                var allocatedCard = Math.Min(doc.CardAmount, Math.Max(0m, remaining));
                remaining -= allocatedCard;
                var allocatedBank = Math.Min(doc.BankAmount, Math.Max(0m, remaining));
                remaining -= allocatedBank;
                var allocatedCash = Math.Min(doc.CashAmount, Math.Max(0m, remaining));
                remaining -= allocatedCash;

                if (allocatedCard > 0m)
                {
                    var acc = GetOrAdd(paymentMethods, "card_pos");
                    acc.Amount += sign * allocatedCard;
                    if (!isReturn) acc.Orders++;
                }

                if (allocatedBank > 0m)
                {
                    var acc = GetOrAdd(paymentMethods, "bank_transfer");
                    acc.Amount += sign * allocatedBank;
                    if (!isReturn) acc.Orders++;
                }

                if (allocatedCash > 0m)
                {
                    var acc = GetOrAdd(paymentMethods, "cash");
                    acc.Amount += sign * allocatedCash;
                    if (!isReturn) acc.Orders++;
                }

                if (remaining > 0m)
                {
                    var acc = GetOrAdd(paymentMethods, "other");
                    acc.Amount += sign * remaining;
                }

                return;
            }

            var targetMethod = doc.ExplicitPaymentMethod ?? "other";
            if (doc.Total != 0m || !isReturn)
            {
                var acc = GetOrAdd(paymentMethods, targetMethod);
                acc.Amount += sign * doc.Total;
                if (!isReturn) acc.Orders++;
            }

            return;
        }

        var (paidCashRaw, paidBankRaw, paidCardRaw) = wholesalePayments.GetValueOrDefault(doc.Id);
        if (paidCashRaw > 0m || paidBankRaw > 0m || paidCardRaw > 0m)
        {
            var remaining = doc.Total;
            var allocatedCash = Math.Min(Math.Max(0m, paidCashRaw), Math.Max(0m, remaining));
            remaining -= allocatedCash;
            var allocatedBank = Math.Min(Math.Max(0m, paidBankRaw), Math.Max(0m, remaining));
            remaining -= allocatedBank;
            var allocatedCard = Math.Min(Math.Max(0m, paidCardRaw), Math.Max(0m, remaining));
            remaining -= allocatedCard;

            if (allocatedCash > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "cash");
                acc.Amount += sign * allocatedCash;
                if (!isReturn) acc.Orders++;
            }

            if (allocatedBank > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "bank_transfer");
                acc.Amount += sign * allocatedBank;
                if (!isReturn) acc.Orders++;
            }

            if (allocatedCard > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "card_pos");
                acc.Amount += sign * allocatedCard;
                if (!isReturn) acc.Orders++;
            }

            if (remaining != 0m)
            {
                var acc = GetOrAdd(paymentMethods, "other");
                acc.Amount += sign * remaining;
            }

            return;
        }

        if (doc.CashAmount > 0m || doc.CardAmount > 0m || doc.BankAmount > 0m)
        {
            var remaining = doc.Total;
            var allocatedCash = Math.Min(doc.CashAmount, Math.Max(0m, remaining));
            remaining -= allocatedCash;
            var allocatedBank = Math.Min(doc.BankAmount, Math.Max(0m, remaining));
            remaining -= allocatedBank;
            var allocatedCard = Math.Min(doc.CardAmount, Math.Max(0m, remaining));
            remaining -= allocatedCard;

            if (allocatedCash > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "cash");
                acc.Amount += sign * allocatedCash;
                if (!isReturn) acc.Orders++;
            }

            if (allocatedBank > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "bank_transfer");
                acc.Amount += sign * allocatedBank;
                if (!isReturn) acc.Orders++;
            }

            if (allocatedCard > 0m)
            {
                var acc = GetOrAdd(paymentMethods, "card_pos");
                acc.Amount += sign * allocatedCard;
                if (!isReturn) acc.Orders++;
            }

            if (remaining != 0m)
            {
                var acc = GetOrAdd(paymentMethods, "other");
                acc.Amount += sign * remaining;
            }

            return;
        }

        var wholesaleMethod = doc.ExplicitPaymentMethod ?? "other";
        if (doc.Total != 0m || !isReturn)
        {
            var acc = GetOrAdd(paymentMethods, wholesaleMethod);
            acc.Amount += sign * doc.Total;
            if (!isReturn) acc.Orders++;
        }
    }

    internal static int ResolveDocumentHour(ParsedAccountingDoc doc)
    {
        if (doc.CreatedAt is { } createdAt)
        {
            return KyivTime.ToLocal(createdAt).Hour;
        }

        if (doc.LocalClockHour is >= 0 and <= 23)
        {
            return doc.LocalClockHour.Value;
        }

        if (TryExtractUuidV7Timestamp(doc.Id, out var uuidTimestamp))
        {
            var local = KyivTime.ToLocal(uuidTimestamp);
            if (DateOnly.FromDateTime(local.DateTime) == doc.Day)
            {
                return local.Hour;
            }
        }

        return 0;
    }

    private static bool TryParseInstantTimestamp(string? raw, out DateTimeOffset timestamp)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            timestamp = default;
            return false;
        }

        var trimmed = raw.Trim();
        if (!HasExplicitTimeZone(trimmed))
        {
            timestamp = default;
            return false;
        }

        return DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out timestamp);
    }

    private static void ParseDocumentDateStamp(string raw, bool isNative, out DateTimeOffset? instant, out int? localClockHour)
    {
        instant = null;
        localClockHour = null;

        var trimmed = raw.Trim();
        if (!trimmed.Contains(':', StringComparison.Ordinal))
        {
            return;
        }

        // DNTrade writes shop local Kyiv clock time with a trailing Z / +00:00 (see business-analytics source.py).
        // Parse wall-clock hour directly for naive timestamps and non-native UTC-marked stamps; convert explicit non-UTC offsets.
        if (HasExplicitTimeZone(trimmed))
        {
            if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            {
                if (!isNative && dto.Offset == TimeSpan.Zero)
                {
                    localClockHour = dto.Hour;
                }
                else
                {
                    instant = dto;
                }
            }

            return;
        }

        if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localDt)
            || DateTime.TryParseExact(
                trimmed,
                ["dd.MM.yyyy HH:mm:ss", "dd.MM.yyyy HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out localDt))
        {
            localClockHour = localDt.Hour;
        }
    }

    private static bool HasExplicitTimeZone(string text)
    {
        if (text.EndsWith('Z') || text.EndsWith('z'))
        {
            return true;
        }

        var tIndex = text.IndexOfAny(['T', ' ']);
        if (tIndex < 0) return false;
        var timePart = text[(tIndex + 1)..];
        return timePart.Contains('+', StringComparison.Ordinal) || timePart.Contains('-', StringComparison.Ordinal);
    }

    private static decimal FirstPositiveDecimal(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var el) && TryReadDecimal(el, out var val) && val > 0m && val <= MaxReasonableAmount)
            {
                return val;
            }
        }

        return 0m;
    }

    private static decimal? TryReadDecimalProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && TryReadDecimal(el, out var val) ? val : null;

    private static string? TryReadText(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString()?.Trim(),
            JsonValueKind.Number => el.GetRawText(),
            _ => null,
        };
    }

    private static bool IsNativeAccount(string? sourceAccount) =>
        string.Equals(sourceAccount, NativeAccount, StringComparison.OrdinalIgnoreCase);

    private static string CatalogProductKey(Guid productId) => $"catalog:{productId:D}";

    private static string NormalizeStatus(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    private static string NormalizeKind(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var trimmed = value.Trim();
        return trimmed.Any(char.IsLetter)
            ? string.Concat(trimmed.Where(char.IsLetterOrDigit)).ToLowerInvariant()
            : trimmed.ToLowerInvariant();
    }

    private static string NormalizeIdentifier(string? value)
    {
        var text = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return text is "0" or "00000000-0000-0000-0000-000000000000" ? string.Empty : text;
    }

    private static bool IsReceiptKindToken(string? value) =>
        ReceiptKinds.Contains(NormalizeKind(value));

    private static bool TryExtractUuidV7Timestamp(Guid id, out DateTimeOffset timestamp)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes, bigEndian: true, out _);
        if ((bytes[6] & 0xF0) == 0x70)
        {
            long unixMs = ((long)bytes[0] << 40)
                | ((long)bytes[1] << 32)
                | ((long)bytes[2] << 24)
                | ((long)bytes[3] << 16)
                | ((long)bytes[4] << 8)
                | bytes[5];
            if (unixMs > 0 && unixMs < 4_102_444_800_000L) // before year 2100
            {
                timestamp = DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
                return true;
            }
        }

        timestamp = default;
        return false;
    }

    private static bool TryReadDecimal(JsonElement element, out decimal value)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out value))
        {
            return true;
        }

        if (element.ValueKind == JsonValueKind.String
            && decimal.TryParse(element.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        value = 0m;
        return false;
    }
}
