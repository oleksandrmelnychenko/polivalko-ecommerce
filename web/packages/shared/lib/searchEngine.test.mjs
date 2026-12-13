import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { runInThisContext } from "node:vm";
import ts from "typescript";

const source = readFileSync(new URL("./searchEngine.ts", import.meta.url), "utf8");
const js = ts.transpileModule(source, {
  compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 },
}).outputText;
const engine = {};
runInThisContext(`(exports) => { ${js}\n }`)(engine);

const {
  ukCompare,
  compareSortableValues,
  normalizeSearchText,
  compactCode,
  cyrillicToLatin,
  latinToCyrillic,
  flipKeyboardLayout,
  damerauLevenshtein,
  searchRecords,
  createSearchIndex,
  getHighlightRanges,
  searchCategoryTree,
} = engine;

test("ukCompare sorts Ukrainian alphabet and numbers properly", () => {
  const words = ["Їжак", "Ірис", "Єнот", "Ельф", "Ґрунт", "Граблі", "Газон"];
  const sorted = [...words].sort(ukCompare);
  assert.deepEqual(sorted, ["Газон", "Граблі", "Ґрунт", "Ельф", "Єнот", "Ірис", "Їжак"]);

  assert.ok(ukCompare("Труба 2", "Труба 10") < 0);
  assert.ok(ukCompare("А", null) < 0);
  assert.equal(ukCompare(null, ""), 0);
});

test("compareSortableValues handles numbers, booleans, dates, nulls, and Ukrainian strings", () => {
  assert.ok(compareSortableValues(2, 10) < 0);
  assert.ok(compareSortableValues(false, true) < 0);
  assert.ok(compareSortableValues(new Date("2025-01-01"), new Date("2025-02-01")) < 0);
  assert.ok(compareSortableValues("А", null) < 0);
  assert.ok(compareSortableValues(null, "А") > 0);
  assert.ok(compareSortableValues("Єнот", "Ірис") < 0);
});

test("normalizeSearchText folds diacritics, apostrophes, RU/UK variants, fractions and dimensions", () => {
  assert.equal(normalizeSearchText("GRÜNTEK"), "gruntek");
  assert.equal(normalizeSearchText("Кам’янець-Подільський"), "камянець-подильський");
  assert.equal(normalizeSearchText("Ґрунт 1,5 кг ½\""), 'грунт 1.5 кг 1/2"');
  assert.equal(normalizeSearchText("Трійник 20×25 мм"), "трийник 20x25 мм");
  assert.equal(normalizeSearchText("Відділення №12"), normalizeSearchText("Відділення № 12"));
  assert.equal(normalizeSearchText("Відділення №12"), "виддилення no 12");
});

test("compactCode folds Cyrillic/Latin homoglyphs and strips separators", () => {
  assert.equal(compactCode("МР-100"), compactCode("MP 100"));
  assert.equal(compactCode("GR-600"), compactCode("gr600"));
});

test("transliteration works bidirectionally", () => {
  assert.ok(cyrillicToLatin("гардена").includes("gardena"));
  assert.ok(latinToCyrillic("shlang").some((v) => v.includes("шланг")));
  assert.ok(latinToCyrillic("poliv").some((v) => v.includes("полив")));
});

test("keyboard layout flips handle UK, RU, and reverse Cyrillic->QWERTY", () => {
  const grably = flipKeyboardLayout("uhf,ks");
  assert.ok(grably.some((v) => v.includes("грабл")));

  const category = flipKeyboardLayout("rfntujhbz");
  assert.ok(category.some((v) => v.includes("категор")));

  const hunter = flipKeyboardLayout("ргтеук");
  assert.ok(hunter.includes("hunter"));

  const ryhl = flipKeyboardLayout("hs[kbntkm");
  assert.ok(ryhl.some((v) => v.includes("рихлител")));
});

test("damerauLevenshtein supports adjacent transpositions and early cutoff", () => {
  assert.equal(damerauLevenshtein("ескатор", "секатор", 2), 1);
  assert.equal(damerauLevenshtein("шлнаг", "шланг", 1), 1);
  assert.ok(damerauLevenshtein("абвгд", "яюэьы", 1) > 1);
});

test("searchRecords handles multi-token, translit, diacritics, layout, homoglyphs, units, fuzzy, and weighted ranking", () => {
  const products = [
    {
      id: "1",
      sku: "MP-100",
      barcode: "4820001234567",
      name: "Форсунка ротатор Hunter MP-100 1/2\"",
      brand: "Hunter",
      category: "Все для поливу / Автополив",
      description: "Сектор поливу 90-210 градусів, різьба 1/2 дюйма",
    },
    {
      id: "2",
      sku: "GR-600",
      barcode: "4008423123456",
      name: "Секатор садовий GRÜNTEK Falcon 215 мм",
      brand: "GRÜNTEK",
      category: "Садовий інструмент / Секатори",
      description: "Лезо із загартованої сталі, діаметр зрізу 25 мм",
    },
    {
      id: "3",
      sku: "GD-25",
      barcode: "4078500002500",
      name: "Шланг поливальний Gardena Classic 25мм 20 м",
      brand: "Gardena",
      category: "Все для поливу / Шланги",
      description: "Садовий шланг діаметром 25 мм, 0.5 л/с",
    },
    {
      id: "4",
      sku: "FK-99",
      barcode: "6411501350011",
      name: "Граблі віялові Fiskars Solid",
      brand: "Fiskars",
      category: "Садовий інструмент / Граблі",
      description: "Легкі пластикові граблі для газону",
    },
  ];

  const index = createSearchIndex(products, [
    { name: "sku", weight: 10, isCode: true, value: (p) => [p.sku, p.barcode] },
    { name: "name", weight: 8, value: (p) => p.name },
    { name: "brand", weight: 6, value: (p) => p.brand },
    { name: "category", weight: 5, value: (p) => p.category },
    { name: "description", weight: 2, value: (p) => p.description },
  ]);

  // Diacritics
  assert.equal(index.search("gruntek")[0]?.item.id, "2");
  // Brand phonetic Cyrillic -> Latin
  assert.equal(index.search("гардена")[0]?.item.id, "3");
  assert.equal(index.search("хантер")[0]?.item.id, "1");
  // Latin -> Cyrillic
  assert.equal(index.search("shlang gardena")[0]?.item.id, "3");
  // Homoglyphs + compact SKU
  assert.equal(index.search("мр100")[0]?.item.id, "1");
  assert.equal(index.search("gr600")[0]?.item.id, "2");
  // Mixed keyboard layout
  assert.equal(index.search("uhf,ks Fiskars")[0]?.item.id, "4");
  assert.equal(index.search("ргтеук")[0]?.item.id, "1");
  // First-letter transposition fuzzy
  assert.equal(index.search("ескатор")[0]?.item.id, "2");
  // Units & fractions
  assert.equal(index.search("шланг 25 мм")[0]?.item.id, "3");
  assert.equal(index.search("шланг 25mm")[0]?.item.id, "3");
  assert.equal(index.search("форсунка ½")[0]?.item.id, "1");
  assert.equal(index.search("500 мл шланг")[0]?.item.id, "3");
  // Multi-token out of order across fields
  assert.equal(index.search("автополив форсунка hunter")[0]?.item.id, "1");
});

test("Nova Poshta warehouse numeric & multi-token ranking puts exact number first", () => {
  const warehouses = [
    { id: "15", number: "15", group: "Відділення", label: "Відділення №15: вул. Центральна, 22" },
    { id: "5", number: "5", group: "Відділення", label: "Відділення №5: вул. Шевченка, 10" },
    { id: "25", number: "25", group: "Поштомат", label: "Поштомат №25: вул. 5-та Садова, 1" },
    { id: "12", number: "12", group: "Відділення", label: "Відділення №12: вул. Шевченка, 4" },
  ];

  const fields = [
    { name: "number", weight: 10, isCode: true, value: (w) => w.number },
    { name: "label", weight: 7, value: (w) => w.label },
    { name: "group", weight: 4, value: (w) => w.group },
  ];

  const fiveHits = searchRecords(warehouses, "5", { fields });
  assert.equal(fiveHits[0]?.item.id, "5");

  const multiHits = searchRecords(warehouses, "12 шевченка", { fields });
  assert.equal(multiHits[0]?.item.id, "12");

  const groupHits = searchRecords(warehouses, "поштомат 25", { fields });
  assert.equal(groupHits[0]?.item.id, "25");
});

test("getHighlightRanges maps folded/diacritic/apostrophe/layout matches back to exact original offsets", () => {
  const r1 = getHighlightRanges("Секатор GRÜNTEK Falcon", "gruntek");
  assert.deepEqual(r1, [{ start: 8, end: 15 }]);

  const r2 = getHighlightRanges("Кам’янець-Подільський", "камянець");
  assert.deepEqual(r2, [{ start: 0, end: 9 }]);

  const r3 = getHighlightRanges("Граблі віялові Fiskars", "uhf,ks");
  assert.deepEqual(r3, [{ start: 0, end: 6 }]);
});

test("searchCategoryTree matches ancestor paths, builds breadcrumbs, preserves ancestors, and resists cycles", () => {
  const categories = [
    { id: "root", parentId: null, name: "Все для поливу", slug: "vse-dlya-polyvu", code: "G-1" },
    { id: "drip", parentId: "root", name: "Крапельний полив", slug: "krapelnyy-polyv", code: "G-2" },
    { id: "fittings", parentId: "drip", name: "Фітинги та трійники", slug: "fityngy", code: "G-3", description: "З’єднувачі для стрічки 16мм" },
    { id: "tools", parentId: null, name: "Садовий інструмент", slug: "sadovyy-instrument", code: "G-4" },
    // Malformed cycle node to verify cycle guard
    { id: "cycA", parentId: "cycB", name: "Цикл А" },
    { id: "cycB", parentId: "cycA", name: "Цикл Б" },
  ];

  const res = searchCategoryTree(categories, "полив фітинг");
  assert.equal(res.matches.length, 1);
  assert.equal(res.matches[0].item.id, "fittings");
  assert.equal(res.matches[0].breadcrumb, "Все для поливу / Крапельний полив");
  assert.ok(res.directMatchIds.has("fittings"));
  assert.ok(res.visibleIds.has("root"));
  assert.ok(res.visibleIds.has("drip"));
  assert.ok(res.visibleIds.has("fittings"));
  assert.ok(!res.visibleIds.has("tools"));

  // Description & unit search
  const res2 = searchCategoryTree(categories, "стрічка 16 мм");
  assert.equal(res2.matches[0]?.item.id, "fittings");

  // Translit search
  const res3 = searchCategoryTree(categories, "krapelnyy");
  assert.equal(res3.matches[0]?.item.id, "drip");
});

test("reordered typos, punctuation and units narrow results across fields", () => {
  const rows = [
    { id: 1, name: "Шланг поливальний 25 мм", brand: "Gardena" },
    { id: 2, name: "Шланг поливальний 26 мм", brand: "Gardena" },
    { id: 3, name: "Шланг поливальний 25 мм", brand: "Hunter" },
    { id: 4, name: "Шланг поливальний 125 мм", brand: "Gardena" },
  ];
  const index = createSearchIndex(rows, [
    { name: "name", value: row => row.name },
    { name: "brand", value: row => row.brand },
  ]);
  for (const q of ["шлнаг,gardnea 25мм", "25 mm Gardena/шланг", "Gardena шлнаг 25 мм", "2,5см шланг Gardena"]) {
    assert.deepEqual(index.search(q).map(hit => hit.item.id), [1], q);
  }
  assert.deepEqual(index.search("шланг,насос"), []);
  assert.deepEqual(index.search("Hunter шланг").map(hit => hit.item.id), [3]);
});

test("a full SKU or barcode never fuzzy-matches a changed digit", () => {
  const index = createSearchIndex(["PV-105221", "PV-105222", "4820001234567", "4820001234568"],
    [{ name: "sku", value: s => s, isCode: true }]);
  for (const q of ["PV-105221", "pv105221", "PV 105221"]) {
    assert.deepEqual(index.search(q).map(hit => hit.item), ["PV-105221"]);
  }
  assert.deepEqual(index.search("4820001234567").map(hit => hit.item), ["4820001234567"]);
  assert.deepEqual(index.search("4820001234569"), []);
});

test("separators keep mixed SKUs, fractions and flow rates intact", () => {
  const index = createSearchIndex([
    { id: 1, name: "Шланг Classic 25 мм", brand: "Gardena", sku: "PV-105221" },
    { id: 2, name: "Шланг Comfort 125 мм", brand: "Gardena", sku: "PV-105222" },
    { id: 3, name: "Крапельниця 4 л/год ½", brand: "Hunter", sku: "DV-1" },
    { id: 4, name: "Ємність 4 л", brand: "Hunter", sku: "12" },
  ], [
    { name: "name", value: item => item.name },
    { name: "brand", value: item => item.brand },
    { name: "sku", value: item => item.sku, isCode: true },
  ]);
  for (const q of ["Classic,Gardena", "Gardena;Classic", "шланг25мм", "Gardena/PV-105221", "25мм/Gardena"]) {
    assert.deepEqual(index.search(q).map(hit => hit.item.id), [1], q);
  }
  for (const q of ["4л/год/Hunter", "4 l/h", "1/2", "1/2/Hunter"]) {
    assert.deepEqual(index.search(q).map(hit => hit.item.id), [3], q);
  }
});
