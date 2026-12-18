import { test } from "node:test";
import assert from "node:assert/strict";
import { loadShared, loadShop } from "./helpers/load-ts.mjs";

const { comparisonGroup, comparisonRows } = loadShop("features/compare/model.ts");
const { orderRequest } = loadShop("features/checkout/lib/order-request.ts");
const { validateOrder } = loadShop("features/checkout/lib/validate-order.ts");
const { revealCheckoutFeedback } = loadShop("features/checkout/lib/field-props.tsx");

test("checkout reveals server notices without overriding invalid-field focus", () => {
  const events = [];
  const field = { focus: () => events.push("focus") };
  const alert = { scrollIntoView: ({ block }) => events.push(block) };
  const form = { querySelector: selector => selector === "[data-checkout-notice]" ? alert : field };
  revealCheckoutFeedback(form, { kind: "error", title: "Rate limited" });
  revealCheckoutFeedback(form, { kind: "info", title: "Price changed" });
  revealCheckoutFeedback(form, { kind: "error", title: "Invalid", items: ["Phone"] });
  assert.deepEqual(events, ["nearest", "nearest", "focus"]);
  const missingField = { querySelector: selector => selector === "[data-checkout-notice]" ? alert : null };
  revealCheckoutFeedback(missingField, { kind: "error", title: "Invalid", items: ["Delivery"] });
  assert.equal(events.at(-1), "nearest");
});

const product = (category, attributes = []) => ({ id: category, slug: category, name: category, sku: category, price: { value: "100.00", currency: "UAH" }, inStock: true, category: { slug: category, name: category }, attributes });
test("separate categories and explicit types never share a comparison group", () => {
  assert.notEqual(comparisonGroup(product("vidra")).key, comparisonGroup(product("lopaty")).key);
  assert.notEqual(comparisonGroup(product("instrument", [{ name: "Тип", value: "Відро" }])).key, comparisonGroup(product("instrument", [{ name: "Тип", value: "Лопата" }])).key);
  assert.equal(comparisonGroup(product("instrument", [{ name: "Тип", value: " Лопата " }])).key, comparisonGroup(product("instrument", [{ name: "Тип", value: "лопата" }])).key);
});
test("legacy items without category cannot be silently mixed", () => {
  assert.notEqual(comparisonGroup({ ...product("one"), category: undefined }).key, comparisonGroup({ ...product("two"), category: undefined }).key);
});
test("differences align attributes by name and detect missing values", () => {
  const rows = comparisonRows([product("same", [{ name: "Матеріал", value: "Метал" }, { name: "Об’єм", value: "10 л" }]), product("same", [{ name: "матеріал", value: " метал " }])]);
  assert.equal(rows.find(row => row.key === "attr:матеріал").differs, false);
  assert.equal(rows.find(row => row.key === "attr:об’єм").differs, true);
  assert.deepEqual(rows.find(row => row.key === "attr:об’єм").values, ["10 л", "—"]);
});
const context = { items: [], quote: { total: { value: "100.00" } }, delivery: "pickup", settlement: null, warehouseRef: "", payment: "cash" };
test("price and availability participate in comparison differences", () => {
  const first = product("same");
  const second = { ...product("same"), price: { value: "150.00", currency: "UAH" }, inStock: false };
  const rows = comparisonRows([first, second]);
  assert.equal(rows.find(row => row.key === "price").differs, true);
  assert.equal(rows.find(row => row.key === "availability").differs, true);
  assert.equal(comparisonRows([first, { ...first, price: { value: "100", currency: "UAH" } }]).find(row => row.key === "price").differs, false);
});
function form() {
  const data = new FormData();
  Object.entries({ "customer.lastName": " Покупець ", "customer.firstName": "Олена", phone: "+380671111111", email: "buyer@example.com",
    "recipient.lastName": "Отримувач", "recipient.firstName": " Іван ", "recipient.middleName": "Ігорович",
    recipientPhone: "+380672222222", comment: "  Передати після 15:00  ", acceptOffer: "on" }).forEach(([key, value]) => data.set(key, value));
  return data;
}
test("separate recipient does not replace buyer, comment is preserved", () => {
  const data = form(); data.set("otherRecipient", "on");
  const request = orderRequest(data, context);
  assert.equal(request.customer.name, "Покупець, Олена");
  assert.equal(request.recipient.name, "Отримувач, Іван, Ігорович");
  assert.equal(request.comment, "Передати після 15:00");
  assert.deepEqual(validateOrder(request, data), {});
});
test("unchecked recipient ignores retained hidden fields", () => {
  const data = form();
  const request = orderRequest(data, context);
  assert.equal(request.recipient, null);
  assert.deepEqual(validateOrder(request, data), {});
});
test("checkout accepts national and international Ukrainian numbers and rejects a zero national prefix", () => {
  const data = form();
  for (const [phone, valid] of [["+38 (067) 123-45-67", true], ["0671234567", true], ["671234567", true], ["+380000001262", false], ["06A1234567", false]]) {
    data.set("phone", phone);
    assert.equal(!validateOrder(orderRequest(data, context), data)["customer.phone"], valid, phone);
  }
});
test("recipient and delivery errors block checkout before API submission", () => {
  const data = form(); data.set("otherRecipient", "on"); data.set("recipient.firstName", ""); data.set("recipientPhone", "123");
  const errors = validateOrder(orderRequest(data, { ...context, delivery: "nova_poshta_courier" }), data);
  for (const field of ["recipient.firstName", "recipient.phone", "delivery.settlementRef", "delivery.address.street", "delivery.address.house"]) assert.ok(errors[field]);
});
test("a surname alone cannot pass, and each name field is checked before joining", () => {
  for (const [key, value] of [["firstName", ""], ["lastName", "  "], ["lastName", "І."], ["middleName", "1"], ["lastName", "О, Іван"], ["firstName", "-"]]) {
    const data = form();
    data.set("customer." + key, value);
    assert.ok(validateOrder(orderRequest(data, context), data)["customer." + key]);
  }
});
test("Nova Poshta branch orders require the selected pair, pickup ignores it", () => {
  const data = form();
  const point = { ...context, delivery: "nova_poshta", settlement: { ref: "town" }, warehouseRef: "branch" };
  const request = orderRequest(data, point);
  assert.deepEqual(validateOrder(request, data), {});
  assert.equal(request.delivery.warehouseRef, "branch");
  assert.equal(request.delivery.settlementRef, "town");
  assert.ok(validateOrder(orderRequest(data, { ...point, warehouseRef: "" }), data)["delivery.warehouseRef"]);
  assert.ok(validateOrder(orderRequest(data, { ...point, settlement: null }), data)["delivery.settlementRef"]);
  assert.equal(orderRequest(data, { ...point, delivery: "pickup" }).delivery.warehouseRef, null);
});
test("waybill and saved profile fields preserve names, including legacy and compound ones", () => {
  const { contactParts, contactErrors, orderName, displayOrderName } = loadShared("lib/orderContact.ts");
  const parts = { lastName: "О’Браєн-Коваль", firstName: "Анна Марія", middleName: "Сергіївна" };
  assert.deepEqual(contactErrors(parts, "067 111 22 33"), {});
  assert.deepEqual(contactParts(orderName(parts)), parts);
  assert.equal(displayOrderName(orderName(parts)), "О’Браєн-Коваль Анна Марія Сергіївна");
  assert.equal(displayOrderName("Олена Тестова"), "Олена Тестова");
  assert.deepEqual(contactParts("Олена Тестова"), { lastName: "Тестова", firstName: "Олена", middleName: "" });
  assert.equal(contactParts("Олена").lastName, "");
});

test("settlement blur only accepts a unique exact name", () => {
  const { uniqueSettlementMatch } = loadShop("features/checkout/lib/settlement-match.ts");
  const first = { ref: "a", name: "Дубове", area: "Закарпатська" };
  const second = { ref: "b", name: "Дубове", area: "Волинська" };
  assert.equal(uniqueSettlementMatch("дубове", [first]), first);
  assert.equal(uniqueSettlementMatch("Дуб", [first]), undefined);
  assert.equal(uniqueSettlementMatch("Дубове", [first, second]), undefined);
});
