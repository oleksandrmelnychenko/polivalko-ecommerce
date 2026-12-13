import assert from "node:assert/strict";
import { test } from "node:test";
import { loadShared, loadShop } from "./helpers/load-ts.mjs";

const { formatPrice, formatDateTime } = loadShared("lib/format");

test("pricing switches between whole hryvnias and two fractional digits", () => {
  assert.equal(formatPrice("100.00"), "100\u00a0₴");
  assert.equal(formatPrice(12.5), "12,50\u00a0₴");
  assert.equal(formatPrice("0.05"), "0,05\u00a0₴");
  assert.equal(formatPrice(0), "0\u00a0₴");
});

test("a running console changes the displayed year at midnight in Kyiv", t => {
  t.mock.timers.enable({ apis: ["Date"], now: Date.parse("2025-12-31T21:59:59Z") });
  const iso = "2025-12-31T20:00:00Z";
  assert.doesNotMatch(formatDateTime(iso), /2025/);
  t.mock.timers.tick(1000);
  assert.match(formatDateTime(iso), /2025/);
  assert.doesNotMatch(formatDateTime("2025-12-31T22:00:00Z"), /2026/);
});

test("cart rows use the quoted order and match local quantities by product", () => {
  const { cartRows } = loadShop("features/cart/lib/cart-rows.ts");
  const item = productId => ({ productId, quantity: 1, unitPrice: { value: "15" }, lineTotal: { value: "15" } });
  const rows = cartRows({ items: [item("b"), item("c"), item("a")] }, [{ productId: "a", quantity: 2 }, { productId: "b", quantity: 3 }]);
  assert.deepEqual(rows.map(r => [r.productId, r.quantity]), [["b", 3], ["c", 1], ["a", 2]]);
});
