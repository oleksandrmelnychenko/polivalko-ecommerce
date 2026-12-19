import assert from "node:assert/strict";
import test from "node:test";
import { cartQuantityLabel } from "../src/features/cart/lib/cart-quantity.ts";

test("cart totals keep metres and pieces separate", () => {
  const hose = { byMetre: true, quantity: 10 };
  const fitting = { quantity: 2 };
  assert.equal(cartQuantityLabel([hose]), "10 м");
  assert.equal(cartQuantityLabel([fitting, fitting]), "4 шт.");
  assert.equal(cartQuantityLabel([fitting, hose, hose]), "20 м · 2 шт.");
});
