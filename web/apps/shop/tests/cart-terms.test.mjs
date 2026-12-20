import assert from "node:assert/strict";
import { test } from "node:test";
import { loadShop, loadShared } from "./helpers/load-ts.mjs";

const { paymentTerms, paymentTitle, shippingTerms, selectedTerms } = loadShop("shared/lib/payment-terms.ts");
const { shortageMessage } = loadShop("features/cart/lib/shortage.ts");
const { cartRows } = loadShop("features/cart/lib/cart-rows.ts");
const { formatPrice } = loadShared("lib/format.ts");
const money = n => ({ value: n.toFixed(2), currency: "UAH" });
const cod = { code: "cash_on_delivery", name: "Післяплата у відділенні" };
const pickup = { code: "pay_on_pickup", name: "Під час самовивозу" };
const carrier = { code: "nova_poshta", paymentMethods: [cod] };
const store = { code: "pickup", paymentMethods: [pickup] };

test("cart and checkout use the quoted split, including zero balance, without a client-side threshold", () => {
  for (const [upfront, balance] of [[60, 0], [200, 0], [200, 0.01], [200, 200], [123.45, 45.67]]) {
    const codPrepayment = { required: money(upfront), onDelivery: money(balance) };
    const quote = { codPrepayment, total: money(upfront + balance), deliveryMethods: [carrier, store], items: [] };
    const terms = paymentTerms(codPrepayment);
    assert.deepEqual(terms, { full: balance === 0, upfront: formatPrice(upfront), balance: formatPrice(balance) });
    assert.deepEqual(shippingTerms(quote), terms);
    assert.deepEqual(selectedTerms(quote, cod.code), terms);
    assert.equal(paymentTitle(cod, terms), balance ? cod.name : "Повна передоплата");
    assert.equal(paymentTitle(cod, terms, true), balance ? "Післяплата в поштоматі" : "Повна передоплата");
    assert.equal(paymentTitle(pickup, terms), pickup.name);
  }
});

test("no delivery deposit for pickup, blocked lines or missing quotes, and no COD if disabled", () => {
  const quote = { total: money(400), codPrepayment: { required: money(200), onDelivery: money(200) }, items: [] };
  assert.equal(shippingTerms({ ...quote, deliveryMethods: [store] }), null);
  assert.deepEqual(selectedTerms(quote, pickup.code), { full: false, upfront: formatPrice(0), balance: formatPrice(400) });
  for (const method of ["card", "bank_transfer"]) {
    assert.deepEqual(selectedTerms(quote, method), { full: true, upfront: formatPrice(400), balance: formatPrice(0) });
  }
  assert.equal(shippingTerms({ ...quote, deliveryMethods: [carrier], items: [{ issue: "unavailable" }] }), null);
  assert.equal(shippingTerms({ ...quote, deliveryMethods: [carrier], codPrepayment: null }), null);
  assert.deepEqual(shippingTerms({ ...quote, deliveryMethods: [{ code: "nova_poshta_courier", paymentMethods: [{ code: "card" }] }] }),
    { full: true, upfront: formatPrice(400), balance: formatPrice(0) });
});

test("the four reported shortages show the correct count and do not block checkout", () => {
  for (const [productId, stock] of [["11403", 4], ["12461", 5], ["11315", 9], ["8494", 4]]) {
    const item = { productId, quantity: stock + 1, shortage: { missing: 1, requiresConfirmation: true },
      issue: null, byMetre: false, unitPrice: money(80), lineTotal: money(80 * (stock + 1)) };
    const [row] = cartRows({ items: [item] }, [item]);
    assert.equal(row.issue, null);
    assert.equal(row.warning, `У наявності ${stock} шт. Можливість постачання ще 1 шт. та терміни відправлення підтвердить менеджер.`);
    assert.equal(row.warning, shortageMessage(item));
    assert.equal(cartRows({ items: [item] }, [{ ...item, quantity: stock }])[0].warning, null);
    assert.equal(shortageMessage({ ...item, quantity: stock, shortage: null }), null);
  }
});

test("metres, zero free units and supplier fulfilment respect the quote", () => {
  const line = { quantity: 10, byMetre: true, shortage: { missing: 3, requiresConfirmation: true } };
  assert.match(shortageMessage(line), /У наявності 7 м\. Можливість постачання ще 3 м та/);
  const supplier = shortageMessage({ ...line, shortage: { missing: 10, requiresConfirmation: false } });
  assert.match(supplier, /Замовимо 10 м у постачальника/);
  assert.doesNotMatch(supplier, /менеджер/);
});
