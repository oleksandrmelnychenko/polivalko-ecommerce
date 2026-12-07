import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import ts from 'typescript'
import * as formulaEngine from './formulaEngine.ts'

const {
  DEFAULT_FORMULA,
  computeMarginFloor,
  computeMarginInfo,
  computeMarketStats,
  effectiveCompetitorPrice,
  evaluateRowFormula,
  isDraftModified,
  isDraftRowValid,
  parsePriceDraft,
  roundBenchmarkPrice,
} = formulaEngine

const layoutSource = readFileSync(new URL('./tableLayout.ts', import.meta.url), 'utf8')
const layoutJs = ts.transpileModule(layoutSource, {
  compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 },
}).outputText
const layoutExports = {}
runInThisContext(`(exports, require) => { ${layoutJs}\n }`)(layoutExports, (id) => {
  if (id === './formulaEngine') return formulaEngine
  throw new Error(`Unexpected require: ${id}`)
})
const { reconcileColumnLayout, resolveTableColumns, groupBenchmarkRows } = layoutExports

function makeCell(siteId, { price = null, oldPrice = null, manualPriceOverride = null, inStock = true } = {}) {
  return {
    linkId: `link-${siteId}`,
    siteId,
    productUrl: `https://${siteId}.ua/p/1`,
    externalTitle: 'Дощувач роторний Hunter PGJ-04',
    externalSku: 'PGJ-04',
    price,
    oldPrice,
    manualPriceOverride,
    inStock,
    currency: 'UAH',
    sourceMethod: 'json_ld',
    lastParsedAt: '2026-12-06T10:00:00Z',
    lastError: null,
    previousPrice: null,
    history: [],
  }
}

function makeRow(overrides = {}) {
  return {
    productId: 'prod-1',
    sku: 'PGJ-04',
    navkoloId: '1001',
    name: 'Дощувач роторний Hunter PGJ-04',
    slug: 'hunter-pgj-04',
    imageUrl: null,
    categoryId: 'cat-1',
    categoryName: 'Роторні дощувачі',
    parentCategoryId: 'cat-root',
    parentCategoryName: 'Все для поливу',
    brandId: 'brand-hunter',
    brandName: 'Hunter',
    availableStock: 24,
    isVisible: true,
    price: 920,
    oldPrice: null,
    priceUpdatedAt: '2026-12-01T12:00:00Z',
    purchaseCost: 640,
    purchaseDate: '2026-11-28',
    supplierName: 'ТОВ Іригація Про',
    recommendedPrice: null,
    recommendedOldPrice: null,
    links: {
      s1: makeCell('s1', { price: 890, inStock: true }),
      s2: makeCell('s2', { price: 950, inStock: true }),
      s3: makeCell('s3', { price: 990, inStock: true }),
      s4: makeCell('s4', { price: 810, inStock: false }),
    },
    ...overrides,
  }
}

test('computeMarketStats calculates min, max, avg, median, manual override, and out-of-stock filtering', () => {
  const row = makeRow()
  const stats = computeMarketStats(row, ['s1', 's2', 's3', 's4'], true)
  assert.equal(stats.totalLinked, 4)
  assert.equal(stats.validPriceCount, 3)
  assert.equal(stats.min, 890)
  assert.equal(stats.max, 990)
  assert.equal(stats.median, 950)
  assert.equal(stats.avg, 943.33)
  assert.equal(stats.cheapestSiteId, 's1')
  assert.equal(stats.pricierSiteId, 's3')
  assert.equal(stats.position, 'pricier')
  assert.equal(stats.diffVsMinPct, 3.4)

  // Including out-of-stock competitors brings s4 (810) into stats
  const allStockStats = computeMarketStats(row, ['s1', 's2', 's3', 's4'], false)
  assert.equal(allStockStats.validPriceCount, 4)
  assert.equal(allStockStats.min, 810)
  assert.equal(allStockStats.median, 920) // (890 + 950) / 2

  // Manual override takes priority even on out-of-stock/CAPTCHA pages
  const withManual = makeRow({
    links: {
      s4: makeCell('s4', { price: null, manualPriceOverride: 865, inStock: false }),
    },
  })
  assert.equal(effectiveCompetitorPrice(withManual.links.s4), 865)
  const manualStats = computeMarketStats(withManual, ['s4'], true)
  assert.equal(manualStats.min, 865)
})

test('roundBenchmarkPrice supports none, int, 5, 10, 9, and 99 (...9.90 грн) modes', () => {
  assert.equal(roundBenchmarkPrice(253.456, 'none'), 253.46)
  assert.equal(roundBenchmarkPrice(253.6, 'int'), 254)
  assert.equal(roundBenchmarkPrice(253, '5'), 255)
  assert.equal(roundBenchmarkPrice(251, '5'), 250)
  assert.equal(roundBenchmarkPrice(254, '10'), 250)
  assert.equal(roundBenchmarkPrice(256, '10'), 260)
  assert.equal(roundBenchmarkPrice(254, '9'), 249)
  assert.equal(roundBenchmarkPrice(196, '9'), 199)
  assert.equal(roundBenchmarkPrice(254, '99'), 249.9)
  assert.equal(roundBenchmarkPrice(196, '99'), 199.9)
})

test('evaluateRowFormula supports all base sources and adjustment offsets', () => {
  const row = makeRow()
  const siteIds = ['s1', 's2', 's3', 's4']

  // 1. min_competitor (890) - 2% = 872.2 -> int 872, lowered vs 920 -> oldPrice 920
  const minEval = evaluateRowFormula(
    row,
    { ...DEFAULT_FORMULA, baseSource: 'min_competitor', adjustmentPercent: -2, roundingMode: 'int' },
    siteIds,
  )
  assert.equal(minEval.recommendedPrice, 872)
  assert.equal(minEval.recommendedOldPrice, 920)

  // 2. avg_competitor (943.33) -> rounding '5' -> 945
  const avgEval = evaluateRowFormula(
    row,
    { ...DEFAULT_FORMULA, baseSource: 'avg_competitor', roundingMode: '5', oldPriceRule: 'max_market' },
    siteIds,
  )
  assert.equal(avgEval.recommendedPrice, 945)
  assert.equal(avgEval.recommendedOldPrice, 990)

  // 3. median_competitor (950) + 10 грн -> rounding '9' -> 959
  const medEval = evaluateRowFormula(
    row,
    { ...DEFAULT_FORMULA, baseSource: 'median_competitor', adjustmentFixed: 10, roundingMode: '9' },
    siteIds,
  )
  assert.equal(medEval.recommendedPrice, 959)

  // 4. max_competitor (990) -> rounding '99' -> 989.9
  const maxEval = evaluateRowFormula(
    row,
    { ...DEFAULT_FORMULA, baseSource: 'max_competitor', roundingMode: '99', oldPriceRule: 'clear' },
    siteIds,
  )
  assert.equal(maxEval.recommendedPrice, 989.9)
  assert.equal(maxEval.recommendedOldPrice, null)

  // 5. specific_site (s2 = 950)
  const specEval = evaluateRowFormula(
    row,
    { ...DEFAULT_FORMULA, baseSource: 'specific_site', specificSiteId: 's2', adjustmentFixed: -15, roundingMode: '10' },
    siteIds,
  )
  assert.equal(specEval.recommendedPrice, 940)

  // 6. purchase_cost (640) + 40% = 896 -> rounding '9' -> 899
  const costEval = evaluateRowFormula(
    row,
    { ...DEFAULT_FORMULA, baseSource: 'purchase_cost', adjustmentPercent: 40, roundingMode: '9' },
    siteIds,
  )
  assert.equal(costEval.recommendedPrice, 899)

  // 7. current_price (920) + 5% = 966 -> rounding '5' -> 965
  const curEval = evaluateRowFormula(
    row,
    { ...DEFAULT_FORMULA, baseSource: 'current_price', adjustmentPercent: 5, roundingMode: '5' },
    siteIds,
  )
  assert.equal(curEval.recommendedPrice, 965)
})

test('evaluateRowFormula enforces margin guards and never rounds below minimum margin floor', () => {
  // Cost = 800, minMarginPercent = 20% => floor = 800 / (1 - 0.2) = 1000.00
  assert.equal(computeMarginFloor(800, 20, null), 1000)
  // minMarkupFixed = 250 => floor = 1050.00 (higher of the two wins)
  assert.equal(computeMarginFloor(800, 20, 250), 1050)

  const row = makeRow({
    price: 1100,
    purchaseCost: 800,
    links: {
      s1: makeCell('s1', { price: 850, inStock: true }),
    },
  })

  // Competitor is 850, which is way below floor 1000. Rounding '9' must step UP to 1009 (not 999 < 1000!)
  const guarded9 = evaluateRowFormula(
    row,
    {
      ...DEFAULT_FORMULA,
      baseSource: 'min_competitor',
      minMarginPercent: 20,
      minMarkupFixed: null,
      roundingMode: '9',
    },
    ['s1'],
  )
  assert.equal(guarded9.clampedByMargin, true)
  assert.equal(guarded9.recommendedPrice, 1009)

  const marginCheck = computeMarginInfo(guarded9.recommendedPrice, 800, 20, null)
  assert.ok(marginCheck)
  assert.equal(marginCheck.hasWarning, false)
  assert.ok(marginCheck.marginPct >= 20)

  // Max step clamp limits big jumps when above margin floor
  const stepClamped = evaluateRowFormula(
    makeRow({ price: 1000, purchaseCost: 500, links: { s1: makeCell('s1', { price: 1400, inStock: true }) } }),
    {
      ...DEFAULT_FORMULA,
      baseSource: 'min_competitor',
      minMarginPercent: 15,
      maxChangePercent: 10,
      roundingMode: 'int',
    },
    ['s1'],
  )
  assert.equal(stepClamped.clampedByMaxStep, true)
  assert.equal(stepClamped.recommendedPrice, 1100)
})

test('draft helpers and sticky table column reconciliation calculate offsets accurately', () => {
  assert.equal(parsePriceDraft(' 1 249,90 '), 1249.9)
  const row = makeRow({ price: 920, oldPrice: 990 })
  assert.equal(isDraftModified(row, { priceInput: '920', oldPriceMode: 'unchanged', oldPriceInput: '' }), false)
  assert.equal(isDraftModified(row, { priceInput: '899', oldPriceMode: 'unchanged', oldPriceInput: '' }), true)
  assert.equal(isDraftRowValid({ priceInput: '899', oldPriceMode: 'set', oldPriceInput: '950' }), true)
  assert.equal(isDraftRowValid({ priceInput: '899', oldPriceMode: 'set', oldPriceInput: '850' }), false)

  const sites = [
    { id: 's1', name: 'Rozetka', domain: 'rozetka.com.ua', baseUrl: 'https://rozetka.com.ua', color: '#00a046', isEnabled: true, sortOrder: 1, parserProfile: null, linksCount: 10, lastParsedAt: null },
    { id: 's2', name: 'Епіцентр', domain: 'epicentrk.ua', baseUrl: 'https://epicentrk.ua', color: '#2563eb', isEnabled: true, sortOrder: 2, parserProfile: null, linksCount: 8, lastParsedAt: null },
  ]
  const reconciled = reconcileColumnLayout(null, sites, ['s1', 's2'])
  assert.ok(reconciled.some((c) => c.key === 'site:s1'))
  assert.ok(reconciled.some((c) => c.key === 'site:s2'))

  const resolved = resolveTableColumns(reconciled, sites)
  const productCol = resolved.find((c) => c.key === 'product')
  const draftCol = resolved.find((c) => c.key === 'draft_price')
  assert.equal(productCol?.stickyLeft, 42)
  assert.equal(productCol?.shadowEdge, 'left')
  assert.equal(draftCol?.stickyRight, 0)
  assert.equal(draftCol?.shadowEdge, 'right')

  const groups = groupBenchmarkRows(
    [
      row,
      makeRow({ productId: 'prod-2', categoryId: 'cat-2', categoryName: 'Крапельна стрічка', price: 890 }),
      makeRow({ productId: 'prod-3', categoryId: 'cat-2', categoryName: 'Крапельна стрічка', price: 850 }),
    ],
    'category',
    ['s1', 's2'],
    true,
    { 'prod-1': { priceInput: '899', oldPriceMode: 'unchanged', oldPriceInput: '' } },
    (a, b) => a.price - b.price,
  )
  assert.equal(groups.length, 2)
  assert.equal(groups.find((g) => g.key === 'cat-1')?.draftCount, 1)
  const cat2 = groups.find((g) => g.key === 'cat-2')
  // Both cheaper (850 < 890) and equal (890 == 890) count in cheaperCount, matching KPI strip
  assert.equal(cat2?.cheaperCount, 2)
  assert.deepEqual(
    cat2?.rows.map((r) => r.productId),
    ['prod-3', 'prod-2'],
  )
})
