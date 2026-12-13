import assert from "node:assert/strict";
import { test } from "node:test";
import { loadShop } from "./helpers/load-ts.mjs";

test("guest favorites notify matching cards, the count and other tabs", t => {
  const win = new EventTarget();
  const entries = new Map();
  for (const [key, value] of Object.entries({
    window: win,
    localStorage: {
      getItem: key => entries.get(key) ?? null,
      setItem: (key, value) => entries.set(key, value),
      removeItem: key => entries.delete(key),
    },
  })) {
    const old = Object.getOwnPropertyDescriptor(globalThis, key);
    Object.defineProperty(globalThis, key, { configurable: true, value });
    t.after(() => {
      if (old) Object.defineProperty(globalThis, key, old);
      else delete globalThis[key];
    });
  }

  const store = loadShop("features/favorites/lib/guest-favorites");
  const calls = [];
  const stopA = store.subscribeGuestProduct("a", () => calls.push("a"));
  const stopB = store.subscribeGuestProduct("b", () => calls.push("b"));
  const stopCopy = store.subscribeGuestProduct("a", () => calls.push("copy"));
  const stopCount = store.subscribeGuestFavorites(() => calls.push("count"));
  store.toggleGuestFavorite("a");
  assert.deepEqual(calls.splice(0), ["a", "copy", "count"]);
  stopCopy();
  const storage = key => win.dispatchEvent(Object.assign(new Event("storage"), { key }));
  storage("unrelated");
  storage("polivalko.favorite.v1.b");
  assert.deepEqual(calls.splice(0), ["b", "count"]);
  storage(null);
  assert.deepEqual(calls.splice(0), ["a", "b", "count"]);
  stopA();
  stopB();
  stopCount();
  store.toggleGuestFavorite("a");
  storage(null);
  assert.deepEqual(calls, []);
});
