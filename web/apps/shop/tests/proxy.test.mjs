import assert from "node:assert/strict";
import { existsSync, readFileSync } from "node:fs";
import { createRequire } from "node:module";
import { dirname, resolve } from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import ts from "typescript";

const require = createRequire(import.meta.url);
const { NextRequest } = require("next/server");
const shop = fileURLToPath(new URL("../src/", import.meta.url));
const shared = fileURLToPath(new URL("../../../packages/shared/", import.meta.url));

/** Loads a TS module with its local imports (relative, @/ and @polivalko/shared); packages come from node_modules. */
function load(file, cache = new Map()) {
  if (cache.has(file)) return cache.get(file).exports;
  const loaded = { exports: {} };
  cache.set(file, loaded);
  const js = ts.transpileModule(readFileSync(file, "utf8"), { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText;
  const local = (name) => {
    const base = name.startsWith("@/") ? resolve(shop, name.slice(2)) : name.startsWith("@polivalko/shared/") ? resolve(shared, name.slice(18)) : name.startsWith(".") ? resolve(dirname(file), name) : null;
    if (!base) return require(name);
    return load([`${base}.ts`, `${base}.tsx`, `${base}/index.ts`].find(existsSync), cache);
  };
  new Function("exports", "module", "require", js)(loaded.exports, loaded, local);
  return loaded.exports;
}

process.env.API_INTERNAL_URL = "http://api.test";
const { proxy } = load(resolve(shop, "proxy.ts"));

/** Replaces fetch with an API stub and records the URLs the proxy asked for. */
function api(answer) {
  const calls = [];
  globalThis.fetch = async (url) => {
    calls.push(new URL(url));
    return answer(new URL(url));
  };
  return calls;
}
const json = (body, status = 200) => new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json" } });
const page = (path, mode) => new NextRequest(`http://shop.test${path}`, { headers: mode ? { "sec-fetch-mode": mode } : {} });
const passes = (response) => response.headers.get("x-middleware-next") === "1";

test("client navigations and prefetches skip the checks, opening a page or a crawler does not", async () => {
  const calls = api(() => json({ totalPages: 2 }));
  assert.ok(passes(await proxy(page("/catalog/hoses?page=9", "cors"))));
  assert.ok(passes(await proxy(page("/catalog/hoses?page=9", "same-origin"))));
  assert.equal(calls.length, 0);

  assert.equal((await proxy(page("/catalog/hoses?page=9", "navigate"))).status, 307);
  assert.equal((await proxy(page("/catalog/hoses?page=9"))).status, 307);
  assert.equal(calls.length, 2);
});

test("order pages pass through the proxy so the blocking page route returns 404 directly", async () => {
  const calls = api(() => json({}, 404));
  assert.ok(passes(await proxy(page("/order/PV-1"))));
  assert.ok(passes(await proxy(page("/order/PV-1?token=wrong", "navigate"))));
  assert.equal(calls.length, 0);
});

test("a listing page past the last one redirects to the last page and keeps the filters", async () => {
  const calls = api(() => json({ totalPages: 2 }));
  const response = await proxy(page("/catalog/hoses?page=4&sort=price_desc&brand=Gardena&f=Довжина:20 м"));
  assert.equal(response.status, 307);
  const target = new URL(response.headers.get("location"));
  assert.equal(target.pathname, "/catalog/hoses");
  assert.deepEqual(Object.fromEntries(target.searchParams), { brand: "Gardena", f: "Довжина:20 м", sort: "price_desc", page: "2" });

  const asked = calls[0].searchParams;
  assert.equal(calls[0].pathname, "/api/v1/products");
  assert.deepEqual([asked.get("category"), asked.get("brand"), asked.get("f"), asked.get("sort"), asked.get("page"), asked.get("includeFacets")], ["hoses", "Gardena", "Довжина:20 м", "price_desc", "4", "false"]);

  const catalog = await proxy(page("/catalog?brand=Gardena&page=4"));
  assert.equal(catalog.status, 307);
  assert.equal(new URL(catalog.headers.get("location")).pathname, "/catalog");
  assert.deepEqual(Object.fromEntries(new URL(catalog.headers.get("location")).searchParams), { brand: "Gardena", page: "2" });
  assert.equal(calls[1].searchParams.has("category"), false);
  assert.equal(calls[1].searchParams.get("brand"), "Gardena");

  const catBrand = await proxy(page("/catalog/shlanhy/cellfast?page=5&inStock=true"));
  assert.equal(catBrand.status, 307);
  const catBrandTarget = new URL(catBrand.headers.get("location"));
  assert.equal(catBrandTarget.pathname, "/catalog/shlanhy/cellfast");
  assert.deepEqual(Object.fromEntries(catBrandTarget.searchParams), { inStock: "true", page: "2" });
  assert.equal(calls[2].searchParams.get("category"), "shlanhy");
  assert.equal(calls[2].searchParams.get("brandPage"), "cellfast");
  assert.equal(calls[2].searchParams.get("includeFacets"), "false");

  api(() => json({ totalPages: 1 }));
  const toFirst = await proxy(page("/search?q=%20шланг%20&page=3"));
  assert.equal(toFirst.status, 307);
  assert.equal(new URL(toFirst.headers.get("location")).search, `?q=${encodeURIComponent("шланг")}`, "the first page has no page parameter");
});

test("a listing page in range, the first page or an unknown total renders as usual", async () => {
  let answer = json({ totalPages: 3 });
  const calls = api(() => answer);
  assert.ok(passes(await proxy(page("/catalog/hoses?page=3"))));
  assert.equal(calls.length, 1);

  assert.ok(passes(await proxy(page("/catalog/hoses"))));
  assert.ok(passes(await proxy(page("/catalog/hoses?page=1"))));
  assert.ok(passes(await proxy(page("/search?page=5"))), "search without a query");
  assert.equal(calls.length, 1, "none of these needs the API");

  answer = json({}, 404);
  assert.ok(passes(await proxy(page("/catalog/missing?page=2"))), "the page itself answers 404");
  answer = json({ totalPages: 0 });
  const empty = await proxy(page("/catalog/hoses?page=2&brand=Gardena"));
  assert.equal(empty.status, 307);
  assert.equal(new URL(empty.headers.get("location")).search, "?brand=Gardena");
  answer = json({}, 503);
  assert.ok(passes(await proxy(page("/catalog/hoses?page=9"))));
  globalThis.fetch = async () => { throw new TypeError("fetch failed"); };
  assert.ok(passes(await proxy(page("/catalog/hoses?page=9"))));
});
