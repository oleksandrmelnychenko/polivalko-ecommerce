import assert from "node:assert/strict";
import { test } from "node:test";
import { loadShop } from "./helpers/load-ts.mjs";

const { cartRows } = loadShop("features/cart/lib/cart-rows.ts");
const { awaitingConfirmationNote, isAwaitingConfirmation, orderHeading } = loadShop("features/order/lib/order-view.ts");

test("cartRows exposes deliveryNote and unavailable issue without numeric availableQuantity", () => {
  const localLines = [
    { productId: "p1", quantity: 5, name: "Форсунка Hunter", slug: "forsunka", sku: "H-1", price: "250.00", imageUrl: null },
    { productId: "p2", quantity: 2, name: "Видалений товар", slug: "", sku: "", price: "100.00", imageUrl: null },
  ];

  const unquoted = cartRows(null, localLines);
  assert.equal(unquoted.length, 2);
  assert.equal("availableQuantity" in unquoted[0], false);
  assert.equal(unquoted[0].inStock, true);
  assert.equal(unquoted[0].issue, null);
  assert.equal(unquoted[0].deliveryNote, null);
  assert.equal(unquoted[0].quantity, 5);

  const quote = {
    items: [
      {
        productId: "p1",
        slug: "forsunka",
        sku: "H-1",
        name: "Форсунка Hunter",
        imageUrl: null,
        unitPrice: { value: "250.00", currency: "UAH" },
        quantity: 3,
        inStock: true,
        lineTotal: { value: "1250.00", currency: "UAH" },
        issue: null,
        deliveryNote: "Відправка 1–3 дні",
      },
      {
        productId: "p2",
        slug: "",
        sku: "",
        name: "Товар недоступний",
        imageUrl: null,
        unitPrice: { value: "0.00", currency: "UAH" },
        quantity: 2,
        inStock: false,
        lineTotal: { value: "0.00", currency: "UAH" },
        issue: "unavailable",
        deliveryNote: null,
      },
    ],
    subtotal: { value: "1250.00", currency: "UAH" },
    total: { value: "1250.00", currency: "UAH" },
    deliveryNote: "Доставку оплачуєте за тарифами перевізника",
    deliveryMethods: [],
    dataFresh: true,
    requiresConfirmation: true,
  };

  const quoted = cartRows(quote, localLines);
  assert.equal("availableQuantity" in quoted[0], false);
  assert.equal(quoted[0].quantity, 5);
  assert.equal(quoted[0].deliveryNote, "Відправка 1–3 дні");
  assert.equal(quoted[1].issue, "unavailable");
  assert.equal(quoted[1].slug, "");
});

test("awaitingConfirmation order helpers handle camelCase and PascalCase status and payment copy", () => {
  assert.equal(isAwaitingConfirmation("awaitingConfirmation"), true);
  assert.equal(isAwaitingConfirmation("AwaitingConfirmation"), true);
  assert.equal(isAwaitingConfirmation("awaitingPayment"), false);

  const cardOrder = { status: "awaitingConfirmation", paymentStatus: "pending", paymentMethod: "card" };
  assert.equal(orderHeading(cardOrder), "Замовлення очікує підтвердження");
  assert.match(awaitingConfirmationNote(cardOrder), /оплата карткою стане доступною/i);

  const bankOrder = { status: "awaitingConfirmation", paymentStatus: "pending", paymentMethod: "bank_transfer" };
  assert.match(awaitingConfirmationNote(bankOrder), /реквізити для оплати \(IBAN\)/i);

  const codOrder = { status: "awaitingConfirmation", paymentStatus: "notRequired", paymentMethod: "cash_on_delivery" };
  assert.match(awaitingConfirmationNote(codOrder), /підтвердить замовлення/i);
});
