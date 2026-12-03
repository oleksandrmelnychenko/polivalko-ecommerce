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
