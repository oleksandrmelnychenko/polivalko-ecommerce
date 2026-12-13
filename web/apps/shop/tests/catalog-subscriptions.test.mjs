import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import ts from "typescript";
import { loadShop } from "./helpers/load-ts.mjs";

// Expose the subscription and snapshot passed to React, without mounting the UI.
function loadStore(path, api = {}) {
  const source = readFileSync(new URL("../src/" + path, import.meta.url), "utf8");
  const { outputText } = ts.transpileModule(source, {
    compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 },
  });
  const react = {
    useCallback: fn => fn,
    useSyncExternalStore: (subscribe, read) => ({ subscribe, read }),
  };
  const store = {};
  new Function("exports", "require", outputText)(store, name => {
    if (name === "react") return react;
    if (name === "./abort-timeout") return loadShop("shared/lib/abort-timeout.ts");
    return api;
  });
  return store;
}

test("stock batches notify each affected pack once and skip unrelated products", async () => {
  let available = "b";
  const requests = [];
  const store = loadStore("shared/lib/live-stock.ts", {
    browserApi: { GET: async (_, { params }) => {
      const ids = params.query.ids.split(",");
      requests.push(ids);
      return { data: ids.map(productId => ({ productId, inStock: productId === available })) };
    } },
  });
  const pack = store.useLiveStock("a", ["a", "b"]);
  const other = store.useLiveStock("c");
  let changed = 0;
  let unrelated = 0;
  const drain = () => new Promise(resolve => setTimeout(resolve, 0));
  const stop = pack.subscribe(() => changed++);
  const stopOther = other.subscribe(() => unrelated++);
  await drain();
  assert.deepEqual(requests, [["a", "b", "c"]]);
  assert.equal(pack.read().inStock, true);
  assert.equal(changed, 1);
  assert.equal(unrelated, 1);
  available = null;
  store.recheckStock("b");
  assert.equal(pack.read(), undefined);
  await drain();
  assert.equal(pack.read().inStock, false);
  assert.equal(changed, 3);
  assert.equal(unrelated, 1);
  stop();
  stopOther();
  store.recheckStock("a");
  await drain();
  assert.equal(changed, 3);
});

test("comparison cards share one storage read and respond to changes from another tab", t => {
  const store = loadStore("features/compare/store.ts");
  const win = new EventTarget();
  let raw = null;
  let reads = 0;
  const storage = { getItem: () => { reads++; return raw; } };
  for (const [name, value] of [["window", win], ["localStorage", storage]]) {
    const old = Object.getOwnPropertyDescriptor(globalThis, name);
    Object.defineProperty(globalThis, name, { configurable: true, value });
    t.after(() => {
      if (old) Object.defineProperty(globalThis, name, old);
      else delete globalThis[name];
    });
  }
  const cards = Array.from({ length: 96 }, (_, i) => store.useIsCompared(String(i)));
  let changes = 0;
  const stops = cards.map(card => card.subscribe(() => changes++));
  const send = key => win.dispatchEvent(Object.assign(new Event("storage"), { key }));
  send("unrelated");
  assert.equal(cards.some(card => card.read()), false);
  assert.equal(reads, 1);
  assert.equal(changes, 0);
  raw = JSON.stringify([{ id: "2", name: "Test", sku: "PV", slug: "pv", inStock: true, price: { value: "10", currency: "UAH" } }]);
  send("polivalko.compare.v1");
  assert.equal(cards[2].read(), true);
  assert.equal(store.useComparisonCount().read(), 1);
  assert.equal(reads, 2);
  raw = null;
  send(null);
  assert.equal(cards[2].read(), false);
  stops.forEach(stop => stop());
  send(null);
  assert.equal(reads, 3);
});

const flushStock = () => new Promise(resolve => setTimeout(resolve, 0));

test("stock requests survive a quick return without duplicates and ignore superseded answers", async () => {
  const loads = [];
  const store = loadStore("shared/lib/live-stock.ts", {
    browserApi: { GET: () => {
      const pending = Promise.withResolvers();
      loads.push(pending);
      return pending.promise;
    } },
  });
  const item = store.useLiveStock("item");
  const stop = item.subscribe(() => {});
  await flushStock();
  stop();
  const back = item.subscribe(() => {});
  await flushStock();
  assert.equal(loads.length, 1);
  store.recheckStock("item");
  await flushStock();
  assert.equal(loads.length, 2);
  loads[1].resolve({ data: [{ productId: "item", inStock: false }] });
  await flushStock();
  loads[0].resolve({ data: [{ productId: "item", inStock: true }] });
  await flushStock();
  assert.equal(item.read().inStock, false);
  back();
});

test("catalog navigation bounds inactive stock while retaining visible packs and recent pages", async () => {
  const requests = [];
  const store = loadStore("shared/lib/live-stock.ts", {
    browserApi: { GET: async (_, { params }) => {
      const ids = params.query.ids.split(",");
      requests.push(ids);
      return { data: ids.map(productId => ({ productId, inStock: true })) };
    } },
  });
  const pack = store.useLiveStock("a", ["a", "b"]);
  const stop = pack.subscribe(() => {});
  const items = Array.from({ length: 1200 }, (_, i) => store.useLiveStock(String(i)));
  for (let i = 0; i < items.length; i += 60) {
    const leave = items.slice(i, i + 60).map(item => item.subscribe(() => {}));
    await flushStock();
    leave.forEach(unsubscribe => unsubscribe());
  }
  assert.equal(items.filter(item => item.read() !== undefined).length, 300);
  assert.equal(pack.read().inStock, true);
  const back = items.at(-1).subscribe(() => {});
  await flushStock();
  assert.equal(requests.length, 20);
  back();
  stop();
});

test("leaving a page before batching stock drops only unused ids", async () => {
  const requests = [];
  const store = loadStore("shared/lib/live-stock.ts", {
    browserApi: { GET: async (_, { params }) => {
      requests.push(params.query.ids);
      return { data: [] };
    } },
  });
  const leave = store.useLiveStock("a", ["a", "b"]).subscribe(() => {});
  const stay = store.useLiveStock("b").subscribe(() => {});
  leave();
  await flushStock();
  assert.deepEqual(requests, ["b"]);
  stay();
});

test("later stock batches skip a page that was closed while loading", async () => {
  const first = Promise.withResolvers();
  const requests = [];
  const store = loadStore("shared/lib/live-stock.ts", {
    browserApi: { GET: async (_, { params }) => {
      requests.push(params.query.ids.split(","));
      return first.promise;
    } },
  });
  const leave = Array.from({ length: 150 }, (_, i) => store.useLiveStock(String(i)).subscribe(() => {}));
  await flushStock();
  leave.forEach(stop => stop());
  first.resolve({ data: [] });
  await flushStock();
  assert.deepEqual(requests.map(ids => ids.length), [100]);
});
