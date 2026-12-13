import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { test } from "node:test";
import { loadShared, loadShop, shopSrc } from "./helpers/load-ts.mjs";

const {
  countActiveFilters,
  hrefFor,
  listingIndexState,
  listingSorts,
  MAX_PRICE,
  parseListingParams,
  parsePriceValue,
  toQuery,
} = loadShop("features/catalog/lib/listing-params.ts");
const { createTimedAbort } = loadShop("shared/lib/abort-timeout.ts");
const { getHighlightRanges, searchRecords, ukCompare } = loadShared("lib/searchEngine.ts");

test("malformed attribute filters are dropped, valid ones trimmed and deduplicated case-insensitively", () => {
  const parsed = parseListingParams(
    {
      f: [
        ":",
        "foo:",
        ":bar",
        "   :   ",
        "Колір:   ",
        " Колір : Синій ",
        "колір:синій",
        "Діаметр:16 мм",
      ],
    },
    "/catalog/shlanhy",
  );

  assert.deepEqual(parsed.attrs, ["Колір:Синій", "Діаметр:16 мм"]);
  assert.deepEqual(toQuery({ category: "shlanhy" }, parsed).f, ["Колір:Синій", "Діаметр:16 мм"]);
});

test("attribute filter and brand counts are capped to backend validation limits", () => {
  const manyBrands = Array.from({ length: 65 }, (_, i) => `Brand${i}`);
  const manyAttrs = Array.from({ length: 25 }, (_, i) => `Attr${i}:Val`);
  const parsed = parseListingParams({ brand: manyBrands, f: manyAttrs }, "/catalog");

  assert.equal(parsed.brands.length, 50);
  assert.equal(parsed.attrs.length, 20);
});

test("brands are trimmed, deduplicated case-insensitively, and serialized as repeated query values", () => {
  const parsed = parseListingParams({ brand: "Hunter, Cellfast, hunter,  " }, "/catalog");

  assert.deepEqual(parsed.brands, ["Hunter", "Cellfast"]);
  assert.deepEqual(toQuery({}, parsed).brand, ["Hunter", "Cellfast"]);
  assert.equal(hrefFor("/catalog", {}, parsed, {}), "/catalog?brand=Hunter&brand=Cellfast");
});

test("price parser accepts decimals, rejects invalid/overflow values, and enforces min <= max", () => {
  assert.equal(parsePriceValue("12,50"), 12.5);
  assert.equal(parsePriceValue("0"), undefined);
  assert.equal(parsePriceValue("-50"), undefined);
  assert.equal(parsePriceValue("1e30"), undefined);
  assert.equal(parsePriceValue("1e-31"), undefined);
  assert.equal(parsePriceValue(String(MAX_PRICE + 1)), undefined);
  assert.equal(parsePriceValue(String(MAX_PRICE)), MAX_PRICE);

  const parsed = parseListingParams({ priceMin: "500", priceMax: "120" }, "/catalog");
  assert.equal(parsed.priceMin, 120);
  assert.equal(parsed.priceMax, 500);
  assert.equal(hrefFor("/catalog", {}, parsed, { priceMin: 900, priceMax: 200 }), "/catalog?priceMin=200&priceMax=900");
});

test("brandPage routes ignore external brand query params and never forward brand alongside brandPage", () => {
  const onBrand = parseListingParams({ brand: "Other", inStock: "true" }, "/brands/hunter");
  assert.deepEqual(onBrand.brands, []);
  const qBrand = toQuery({ brandPage: "hunter" }, onBrand);
  assert.equal(qBrand.brand, undefined);
  assert.equal(qBrand.brandPage, "hunter");
  assert.equal(hrefFor("/brands/hunter", {}, onBrand, {}), "/brands/hunter?inStock=true");

  const onCatBrand = parseListingParams({ brand: "Other" }, "/catalog/shlanhy/cellfast");
  assert.deepEqual(onCatBrand.brands, []);
  assert.equal(listingIndexState({ brand: "Other" }, "/brands/hunter").filtered, true);
  assert.equal(listingIndexState({ brand: "Other" }, "/catalog/shlanhy/cellfast").filtered, true);
});

test("sale page ignores redundant onSale=true in active filters while marking it noindex", () => {
  const parsed = parseListingParams({ onSale: "true", page: "2" }, "/sale");
  assert.equal(parsed.onSale, false);
  assert.equal(hrefFor("/sale", {}, parsed, {}), "/sale?page=2");
  assert.equal(toQuery({ onSale: true }, parsed).onSale, true);
  assert.equal(listingIndexState({ onSale: "true" }, "/sale").filtered, true);
});

test("search route supports category filter and relevance sort label", () => {
  const parsed = parseListingParams({ q: "шланг", category: "Shlanhy", sort: "relevance" }, "/search");
  assert.equal(parsed.category, "shlanhy");
  assert.equal(parsed.sort, "recommended");
  assert.equal(toQuery({ q: "шланг" }, parsed).sort, "relevance");
  assert.equal(toQuery({ q: "шланг" }, { ...parsed, sort: "seasonal" }).sort, "seasonal");
  assert.equal(toQuery({}, parsed).sort, undefined);
  assert.equal(toQuery({ q: "шланг" }, parsed).category, "shlanhy");
  assert.equal(hrefFor("/search", { q: "шланг" }, parsed, {}), `/search?q=${encodeURIComponent("шланг")}&category=shlanhy`);
  assert.equal(listingSorts("/search")[0].label, "За відповідністю");

  // Outside /search, ?category=... is ignored and flagged as extra query param for noindex.
  const onCatalog = parseListingParams({ category: "shlanhy" }, "/catalog");
  assert.equal(onCatalog.category, undefined);
  assert.equal(listingIndexState({ category: "shlanhy" }, "/catalog").filtered, true);
});

test("listingIndexState flags unknown, malformed, and redundant default params as filtered while keeping tracking params indexable", () => {
  assert.equal(listingIndexState({ utm_source: "google", gclid: "abc", fbclid: "123" }, "/catalog/shlanhy").filtered, false);
  assert.equal(listingIndexState({ page: "2", utm_medium: "cpc" }, "/catalog").filtered, false);
  assert.equal(listingIndexState({ page: "2", utm_medium: "cpc" }, "/catalog").page, 2);

  for (const bad of [
    { unknownTrap: "1" },
    { f: "bad" },
    { priceMin: "abc" },
    { priceMin: "-5" },
    { sort: "bogus" },
    { sort: "recommended" },
    { pageSize: "24" },
    { inStock: "false" },
  ]) {
    assert.equal(listingIndexState(bad, "/catalog/shlanhy").filtered, true, `Expected filtered=true for ${JSON.stringify(bad)}`);
  }
});

test("createTimedAbort distinguishes manual caller abort from timeout", async () => {
  const manual = createTimedAbort(5_000);
  manual.abort();
  assert.equal(manual.signal.aborted, true);
  assert.equal(manual.isAbortedByCaller(), true);
  assert.equal(manual.isTimedOut(), false);

  const timed = createTimedAbort(15);
  await new Promise((r) => setTimeout(r, 40));
  assert.equal(timed.signal.aborted, true);
  assert.equal(timed.isTimedOut(), true);
  assert.equal(timed.isAbortedByCaller(), false);
  timed.cleanup();
});

test("shared searchEngine matches diacritics, translit, layout, multi-token warehouses, and UK sort cleanly", () => {
  const brands = [
    { name: "GRÜNTEK", slug: "gruntek" },
    { name: "Hunter", slug: "hunter" },
    { name: "Fiskars", slug: "fiskars" },
    { name: "Сімейний Сад", slug: "simeinyi-sad" },
  ];

  const byDiacritic = searchRecords(brands, "gruntek", {
    fields: [{ name: "name", weight: 9, value: (b) => b.name }],
  });
  assert.equal(byDiacritic[0]?.item.name, "GRÜNTEK");

  const byTranslit = searchRecords(brands, "хантер", {
    fields: [
      { name: "name", weight: 9, value: (b) => b.name },
      { name: "slug", weight: 6, value: (b) => b.slug },
    ],
  });
  assert.equal(byTranslit[0]?.item.name, "Hunter");

  const warehouses = [
    { ref: "15", code: "15", label: "Відділення №15, вул. Перемоги, 5", group: "Відділення" },
    { ref: "5", code: "5", label: "Відділення №5, вул. Шевченка, 12", group: "Відділення" },
    { ref: "34", code: "34", label: "Поштомат №34, вул. Шевченка, 8", group: "Поштомати" },
  ];

  const byNumber = searchRecords(warehouses, "№ 5", {
    fields: [
      { name: "code", weight: 10, isCode: true, value: (w) => w.code },
      { name: "label", weight: 8, value: (w) => w.label },
      { name: "group", weight: 4, value: (w) => w.group },
    ],
  });
  assert.equal(byNumber[0]?.item.ref, "5");

  const byMultiToken = searchRecords(warehouses, "поштомат шевченка", {
    fields: [
      { name: "code", weight: 10, isCode: true, value: (w) => w.code },
      { name: "label", weight: 8, value: (w) => w.label },
      { name: "group", weight: 4, value: (w) => w.group },
    ],
  });
  assert.equal(byMultiToken[0]?.item.ref, "34");

  const ranges = getHighlightRanges("Секатор GRÜNTEK 200 мм", "gruntek");
  assert.ok(ranges.length > 0);
  assert.equal("Секатор GRÜNTEK 200 мм".slice(ranges[0].start, ranges[0].end), "GRÜNTEK");

  const sortedUk = ["Ірис", "Єнот", "Айстра", "Їжак", "Ґрунт"].sort(ukCompare);
  assert.deepEqual(sortedUk, ["Айстра", "Ґрунт", "Єнот", "Ірис", "Їжак"]);
});

test("countActiveFilters lives in shared listing-params and client boundaries stay clean", () => {
  const parsed = parseListingParams(
    {
      category: "shlanhy",
      brand: ["Hunter", "Cellfast"],
      f: ["Діаметр:16 мм"],
      inStock: "true",
      onSale: "true",
      priceMin: "100",
    },
    "/search",
  );
  assert.equal(countActiveFilters(parsed), 7);
  assert.equal(countActiveFilters(parsed, { saleOnly: true }), 6);
  assert.equal(countActiveFilters(parsed, { lockBrand: true }), 5);

  const activeFiltersSrc = readFileSync(resolve(shopSrc, "features/catalog/components/listing-active-filters.tsx"), "utf8");
  assert.equal(/export\s+(?:function|const)\s+countActiveFilters\b/.test(activeFiltersSrc), false);

  const catalogListingSrc = readFileSync(resolve(shopSrc, "features/catalog/components/catalog-listing.tsx"), "utf8");
  assert.match(catalogListingSrc, /import\s*\{[^}]*\bcountActiveFilters\b[^}]*\}\s*from\s*"\.\.\/lib\/listing-params"/);

  const inCartSrc = readFileSync(resolve(shopSrc, "features/cart/components/in-cart-button.tsx"), "utf8");
  assert.match(inCartSrc, /^"use client";/);
});
