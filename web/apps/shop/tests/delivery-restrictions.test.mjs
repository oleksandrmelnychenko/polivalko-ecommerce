import assert from "node:assert/strict";
import { test } from "node:test";
import { loadShop } from "./helpers/load-ts.mjs";

const { deliveryPoint, codBalance } = loadShop("features/checkout/lib/delivery.ts");
const locations = [{ ref: "a", type: "branch" }, { ref: "b", type: "Postomat" }];

test("a previous locker cannot be submitted for restricted items", () => {
  assert.equal(deliveryPoint(locations, "b", "standard").postomat, true);
  assert.deepEqual(deliveryPoint(locations, "b", "no_postomat"), { options: [locations[0]], ref: "", postomat: false });
  assert.equal(deliveryPoint(locations, "a", "no_postomat").ref, "a");
  assert.deepEqual(deliveryPoint(locations, "a", "pickup_only"), { options: [], ref: "", postomat: false });
});

test("locker balance is payable before collection, branch balance on collection", () => {
  assert.equal(codBalance("7 570 ₴", false), "7 570 ₴ при отриманні");
  assert.match(codBalance("7 570 ₴", true), /Решту 7 570 ₴ сплатіть до отримання/);
});
