import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import ts from "typescript";
class CartWriteUnavailable extends Error {}

function load(api) {
  const source = readFileSync(new URL("../src/features/cart/lib/cart-store.ts", import.meta.url), "utf8");
  const js = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText;
  const loaded = { exports: {} };
  const require = (name) => name.includes("quantity") ? { MAX_QUANTITY: 9999 } : name.includes("customer") ? {} : { ...api, CartWriteUnavailable };
  new Function("exports", "module", "require", js)(loaded.exports, loaded, require);
  return loaded.exports;
}
const empty = (id = "cart") => ({ id, revision: 0, items: [], lastOrder: null });
const line = (quantity) => ({ productId: "p", quantity, name: "Product", slug: "product", sku: "P", unitPrice: { value: "100.00", currency: "UAH" } });

test("product quantities follow optimistic changes and never leak across owners", async () => {
  const store = load({
    openCart: async owner => ({ ...empty(), items: owner ? [] : [line(2)] }),
    saveCart: async cart => cart,
  });
  store.connect("guest");
  await store.settledCart();
  assert.equal(store.getItemQuantity("guest", "p"), 2);
  assert.equal(store.getItemQuantity("guest", "missing"), 0);
  assert.equal(store.getItemQuantity("other", "p"), 0);
  store.setQuantity("p", 5);
  assert.equal(store.getItemQuantity("guest", "p"), 5);
  store.connect("other");
  assert.equal(store.getItemQuantity("guest", "p"), 0);
  await store.settledCart();
  assert.equal(store.getItemQuantity("other", "p"), 0);
});

test("retry saves the failed absolute quantity, skips an acknowledged write and preserves a newer cart", async () => {
  for (const mode of ["unsaved", "applied", "changed"]) {
    let server = { ...empty(), items: [line(1)] };
    let puts = 0;
    const store = load({
      openCart: async () => server,
      saveCart: async (_cart, items) => {
        puts++;
        if (puts > 1 || mode === "applied") server = { ...server, revision: server.revision + 1, items: [line(items[0].quantity)] };
        if (puts === 1) throw new CartWriteUnavailable("Temporary failure");
        return server;
      },
    });
    store.connect("guest"); await store.settledCart();
    store.setQuantity("p", 2);
    await assert.rejects(store.settledCart());
    if (mode === "changed") server = { ...server, revision: 1, items: [line(5)] };
    await store.refreshCart(true);
    assert.equal(store.getSnapshot().error, null);
    assert.equal(puts, mode === "unsaved" ? 2 : 1);
    assert.equal(server.items[0].quantity, mode === "changed" ? 5 : 2);
  }
});

test("reload replays an unsent quantity only for the same owner, cart and revision", async (t) => {
  const entries = new Map();
  const original = Object.getOwnPropertyDescriptor(globalThis, "sessionStorage");
  Object.defineProperty(globalThis, "sessionStorage", { configurable: true, value: {
    getItem: key => entries.get(key) ?? null,
    setItem: (key, value) => entries.set(key, value),
    removeItem: key => entries.delete(key),
  } });
  t.after(() => { if (original) Object.defineProperty(globalThis, "sessionStorage", original); else delete globalThis.sessionStorage; });
  let server = { ...empty(), items: [line(2)] };
  const api = {
    openCart: async () => server,
    saveCart: async (cart, items) => server = { ...cart, revision: cart.revision + 1, items: [line(items[0].quantity)] },
  };
  const tab = load(api);
  tab.connect("guest"); await tab.settledCart();
  tab.setQuantity("p", 3);
  const draft = new Map(entries);
  assert.equal(draft.size, 1);
  await tab.settledCart();
  for (const [owner, revision, expected] of [["guest", 0, 3], ["guest", 7, 2], ["another", 0, 2]]) {
    for (const [k, v] of draft) entries.set(k, v);
    server = { ...empty(), revision, items: [line(2)] };
    const reloaded = load(api);
    reloaded.connect(owner);
    assert.equal((await reloaded.settledCart()).items[0].quantity, expected);
    assert.equal(entries.size, 0);
  }
});

test("reload reads server cart without browser storage, and repeated initialization opens once", async () => {
  let opens = 0;
  const store = load({ openCart: async () => { opens++; return { ...empty(), revision: 7, items: [line(2)] }; } });
  store.connect("guest"); store.connect("guest");
  const cart = await store.settledCart();
  assert.equal(opens, 1);
  assert.equal(cart.revision, 7);
  assert.equal(store.getSnapshot().lines[0].quantity, 2);
});

test("cart updates are serialized and a conflicting write reloads without overwriting newer contents", async () => {
  let server = { ...empty(), items: [line(1)] };
  const revisions = [];
  let conflict = false;
  const store = load({
    openCart: async () => server,
    saveCart: async (cart, items) => {
      revisions.push(cart.revision);
      if (conflict) { server = { ...server, revision: 9, items: [line(9)] }; throw new Error("cart changed"); }
      server = { ...server, revision: cart.revision + 1, items: [line(items[0].quantity)] };
      return server;
    },
  });
  store.connect("customer-a"); await store.settledCart();
  store.update((rows) => rows.map((r) => ({ ...r, quantity: r.quantity + 1 })));
  store.update((rows) => rows.map((r) => ({ ...r, quantity: r.quantity + 1 })));
  await store.settledCart();
  assert.deepEqual(revisions, [0, 1]);
  assert.equal(store.getSnapshot().lines[0].quantity, 3);
  conflict = true;
  store.update((rows) => rows.map((r) => ({ ...r, quantity: 4 })));
  await assert.rejects(store.settledCart());
  assert.equal(store.getSnapshot().lines[0].quantity, 9);
  assert.equal(store.getSnapshot().error, "cart changed");
});

test("late response from the previous account cannot replace the current account cart", async () => {
  let resolveOld;
  let opens = 0;
  const store = load({ openCart: () => ++opens === 1 ? new Promise((resolve) => { resolveOld = resolve; }) : Promise.resolve(empty("new-account")) });
  store.connect("old-account");
  store.connect("new-account");
  await store.settledCart();
  resolveOld({ ...empty("old-account"), items: [line(99)] });
  await new Promise((resolve) => setImmediate(resolve));
  assert.equal(store.getSnapshot().cart.id, "new-account");
  assert.equal(store.getSnapshot().lines.length, 0);
});

test("checkout waiting for the previous cart cannot settle with the next account's cart", async () => {
  let resolveOld;
  let opens = 0;
  const store = load({
    openCart: () => ++opens === 1
      ? new Promise((resolve) => { resolveOld = resolve; })
      : Promise.resolve(empty("new-account")),
  });
  store.connect("old-account");
  const checkout = store.settledCart();
  store.connect("new-account");
  await store.settledCart();
  resolveOld(empty("old-account"));
  await assert.rejects(checkout, /Сеанс змінився/);
});

function withBrowser(pathname, initialCookie, run) {
  const prevDoc = globalThis.document;
  const prevWin = globalThis.window;
  let cookie = initialCookie;
  globalThis.document = {
    get cookie() { return cookie; },
    set cookie(v) {
      const pair = String(v).split(";")[0];
      const [name, value] = pair.split("=");
      const entries = cookie.split(";").map((s) => s.trim()).filter(Boolean).filter((s) => !s.startsWith(`${name}=`));
      if (value) entries.push(`${name}=${value}`);
      cookie = entries.join("; ");
    },
  };
  globalThis.window = { location: { pathname, protocol: "https:" } };
  return Promise.resolve().then(() => run(() => cookie)).finally(() => {
    if (prevDoc === undefined) delete globalThis.document; else globalThis.document = prevDoc;
    if (prevWin === undefined) delete globalThis.window; else globalThis.window = prevWin;
  });
}

test("anonymous visitor on a public page skips /cart/open until adding an item, then writes pv_cart_hint", async () => {
  await withBrowser("/", "", async (readCookie) => {
    let opens = 0;
    let saves = 0;
    const store = load({
      openCart: async () => { opens++; return empty("guest-1"); },
      saveCart: async (cart, items) => {
        saves++;
        return { ...cart, revision: cart.revision + 1, items: items.map((i) => ({ ...line(i.quantity), productId: i.productId })) };
      },
    });
    store.connect("guest");
    assert.equal(opens, 0);
    assert.equal(store.getSnapshot().ready, true);
    assert.equal(readCookie(), "");

    store.update(() => [{ productId: "p", quantity: 1, name: "Product", slug: "product", sku: "P", price: "100.00", imageUrl: null }]);
    await store.settledCart();
    assert.equal(opens, 1);
    assert.equal(saves, 1);
    assert.match(readCookie(), /pv_cart_hint=1/);
  });
});

test("anonymous visitor with pv_cart_hint=1 or on /checkout opens the server cart immediately", async () => {
  await withBrowser("/", "pv_cart_hint=1", async () => {
    let opens = 0;
    const store = load({ openCart: async () => { opens++; return { ...empty("guest-2"), items: [line(1)] }; } });
    store.connect("guest");
    await store.settledCart();
    assert.equal(opens, 1);
  });

  await withBrowser("/checkout", "", async () => {
    let opens = 0;
    const store = load({ openCart: async () => { opens++; return empty("guest-3"); } });
    store.connect("guest");
    await store.settledCart();
    assert.equal(opens, 1);
  });
});

test("refresh cannot replay a debounced edit over another tab's newer revision or cart", async () => {
  for (const changed of [{ revision: 2 }, { id: "replacement" }]) {
    let server = { ...empty(), items: [line(1)] };
    let puts = 0;
    const store = load({
      openCart: async () => server,
      saveCart: async (_, items) => { puts++; return { ...server, items: [line(items[0].quantity)] }; },
    });
    store.connect("guest");
    await store.settledCart();
    store.setQuantity("p", 3);
    server = { ...server, ...changed, items: [line(8)] };
    await store.refreshCart();
    await assert.rejects(store.settledCart());
    assert.equal(store.getSnapshot().lines[0].quantity, 8);
    assert.equal(puts, 0);
    await store.refreshCart(true);
    assert.equal((await store.settledCart()).items[0].quantity, 8);
  }
});

test("same-revision refresh keeps edits, reverting before flush skips the write", async () => {
  let server = { ...empty(), items: [line(1)] };
  let puts = 0;
  const store = load({
    openCart: async () => server,
    saveCart: async (cart, items) => {
      puts++;
      return server = { ...cart, revision: cart.revision + 1, items: [line(items[0].quantity)] };
    },
  });
  store.connect("guest");
  await store.settledCart();
  store.setQuantity("p", 2);
  await store.refreshCart();
  assert.equal((await store.settledCart()).items[0].quantity, 2);
  store.setQuantity("p", 5);
  store.setQuantity("p", 2);
  await store.settledCart();
  assert.equal(puts, 1);
  assert.equal(store.getSnapshot().saving, false);
});

test("one batch adds multiple products in one write and merges existing quantities", async () => {
  const cart = { ...empty(), items: [line(2)] };
  const writes = [];
  const store = load({
    openCart: async () => cart,
    saveCart: async (current, items) => {
      writes.push(items);
      return { ...current, revision: 1, items: items.map(i => ({ ...line(i.quantity), productId: i.productId })) };
    },
  });
  store.connect("guest");
  await store.settledCart();
  const product = store.getSnapshot().lines[0];
  store.addLines([{ ...product, quantity: 3 }, { ...product, productId: "second", quantity: 4 }]);
  await store.settledCart();
  assert.deepEqual(writes, [[{ productId: "p", quantity: 5 }, { productId: "second", quantity: 4 }]]);
});

test("editing during retry wins over the snapshot from the failed save", async () => {
  let server = { ...empty(), items: [line(1)] };
  const quantities = [];
  const store = load({
    openCart: async () => server,
    saveCart: async (cart, items) => {
      quantities.push(items[0].quantity);
      if (quantities.length === 1) throw new CartWriteUnavailable("offline");
      return server = { ...cart, revision: cart.revision + 1, items: [line(items[0].quantity)] };
    },
  });
  store.connect("guest");
  await store.settledCart();
  store.setQuantity("p", 2);
  await assert.rejects(store.settledCart());
  const retry = store.refreshCart(true);
  store.setQuantity("p", 4);
  await retry;
  assert.equal((await store.settledCart()).items[0].quantity, 4);
  assert.deepEqual(quantities, [2, 4]);
});
