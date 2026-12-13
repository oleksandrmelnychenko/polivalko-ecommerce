import assert from "node:assert/strict";
import { test } from "node:test";
import { loadShop } from "./helpers/load-ts.mjs";

const { repeatQuantity, repeatStatus } = loadShop("features/account/lib/repeat-result.ts");

test("repeating a purchase respects units already in the cart", () => {
  assert.equal(repeatQuantity(3, 2, 1), 1);
  assert.equal(repeatQuantity(3, 2, 0), 2);
  assert.equal(repeatQuantity(1, 8, 2), 1);
  assert.equal(repeatQuantity(3, 2, 2), 0);
  assert.equal(repeatQuantity(3, 2, 3), 0);
});

test("a full cart line is distinguished from an unavailable product", () => {
  const full = repeatStatus(0, 2, ["Довгий"], [], ["Короткий"]);
  assert.equal(full.kind, "info");
  assert.match(full.text, /Немає в наявності: Довгий/);
  assert.match(full.text, /уже в кошику: Короткий/);
  assert.equal(repeatStatus(0, 1, ["Довгий"], [], []).kind, "error");
});

test("repeat order fills only free slots but still tops up existing products", () => {
  const { planRepeat } = loadShop("features/account/lib/repeat-result.ts");
  const quantities = new Map(Array.from({ length: 49 }, (_, index) => [String(index), 1]));
  quantities.set("0", 9998);
  const item = (id, inStock = true) => ({ productId: id, name: id, inStock, quantity: 4, unitPrice: { value: "20" } });
  const items = [item("missing", false), item("first"), item("second"), item("0")];
  const plan = planRepeat(items, [{ productId: "second", name: "Шланг" }], quantities);
  assert.deepEqual(plan.additions.map(l => [l.productId, l.quantity]), [["first", 4], ["0", 1]]);
  assert.match(plan.status.text, /Не додано: Шланг/);
  assert.match(plan.status.text, /Немає в наявності: missing/);
  assert.match(plan.status.text, /Додано частково/);
  quantities.set("first", 4);
  const full = planRepeat([item("third")], [], quantities);
  assert.equal(full.additions.length, 0);
  assert.match(full.status.text, /максимум 50/);
});
