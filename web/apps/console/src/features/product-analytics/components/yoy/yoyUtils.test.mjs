import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import ts from 'typescript'

const source = readFileSync(new URL('./yoyUtils.ts', import.meta.url), 'utf8')
const js = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS } }).outputText
const lib = {}
runInThisContext(`(exports) => { ${js}\n }`)(lib)

const cell = (net, profit = null, qty = null, avgPrice = null) => ({
  net,
  gross: Math.max(0, net),
  returns: net < 0 ? Math.abs(net) : 0,
  profit,
  coverage: profit !== null ? 1 : null,
  margin: profit !== null && net > 0 ? Math.round((profit / net) * 10000) / 10000 : null,
  qty,
  soldQty: qty,
  returnedQty: 0,
  avgPrice: avgPrice ?? (qty && qty > 0 ? Math.round((Math.max(0, net) / qty) * 100) / 100 : null),
  lines: 1,
})

test('computeClientDelta handles growing, falling, new, lost, missing COGS, and profit turnaround safely', () => {
  const growing = lib.computeClientDelta({ '2025': cell(1000, 400, 10), '2026': cell(1500, 600, 12) }, '2025', '2026', 'net')
  assert.equal(growing.status, 'growing')
  assert.equal(growing.netAbs, 500)
  assert.equal(growing.netPct, 0.5)
  assert.equal(growing.qtyAbs, 2)
  assert.equal(growing.qtyPct, 0.2)
  assert.equal(growing.avgPriceAbs, 25)
  assert.equal(growing.avgPricePct, 0.25)

  const newItem = lib.computeClientDelta({ '2026': cell(450, 200, 3) }, '2025', '2026', 'net')
  assert.equal(newItem.status, 'new')
  assert.equal(newItem.netAbs, 450)
  assert.equal(newItem.netPct, null)
  assert.equal(lib.formatDeltaPct(newItem.netPct, newItem.status), 'Нова позиція')

  const lostItem = lib.computeClientDelta({ '2025': cell(900, 300, 9) }, '2025', '2026', 'net')
  assert.equal(lostItem.status, 'lost')
  assert.equal(lostItem.netAbs, -900)
  assert.equal(lostItem.netPct, -1)
  assert.equal(lib.formatDeltaPct(lostItem.netPct, lostItem.status), 'Без продажів')

  // Missing COGS (profit=null in 2025, known in 2026) MUST produce profitAbs=null and NOT 'new'!
  const missingCogs = lib.computeClientDelta({ '2025': cell(1000, null, 10), '2026': cell(1200, 300, 12) }, '2025', '2026', 'profit')
  assert.equal(missingCogs.profitAbs, null)
  assert.equal(missingCogs.profitPct, null)
  assert.equal(missingCogs.status, 'flat')

  // Negative-to-positive profit turnaround MUST be 'growing', NOT 'new'!
  const turnaround = lib.computeClientDelta({ '2025': cell(1000, -100, 10), '2026': cell(1000, 200, 10) }, '2025', '2026', 'profit')
  assert.equal(turnaround.status, 'growing')
  assert.equal(turnaround.profitAbs, 300)
  assert.equal(turnaround.profitPct, null)
})

test('transformTreeForView keeps categories with new/lost SKUs via skuPairCounts and pins unknown last', () => {
  const nodes = [
    {
      id: 'unknown',
      name: 'Без категорії',
      depth: 0,
      skuCount: 1,
      directSkuCount: 1,
      childCount: 0,
      unit: 'шт',
      mixedUnits: false,
      byYear: { '2025': cell(500), '2026': cell(100) },
      delta: lib.computeClientDelta({ '2025': cell(500), '2026': cell(100) }, '2025', '2026', 'net'),
      skuPairCounts: { '2025|2026': { new: 0, lost: 1, growing: 0, falling: 0, stockoutFalling: 0 } },
      children: [],
    },
    {
      id: 'irr',
      name: 'Автополив',
      depth: 0,
      skuCount: 2,
      directSkuCount: 0,
      childCount: 2,
      unit: 'шт',
      mixedUnits: false,
      byYear: { '2025': cell(1000), '2026': cell(1500) },
      delta: lib.computeClientDelta({ '2025': cell(1000), '2026': cell(1500) }, '2025', '2026', 'net'),
      skuPairCounts: { '2025|2026': { new: 1, lost: 0, growing: 1, falling: 1, stockoutFalling: 0 } },
      children: [
        {
          id: 'rot',
          name: 'Роторні',
          depth: 1,
          skuCount: 1,
          directSkuCount: 1,
          childCount: 0,
          unit: 'шт',
          mixedUnits: false,
          byYear: { '2025': cell(500), '2026': cell(1200) },
          delta: lib.computeClientDelta({ '2025': cell(500), '2026': cell(1200) }, '2025', '2026', 'net'),
          skuPairCounts: { '2025|2026': { new: 1, lost: 0, growing: 1, falling: 0, stockoutFalling: 0 } },
          children: [],
        },
        {
          id: 'drip',
          name: 'Крапельний',
          depth: 1,
          skuCount: 1,
          directSkuCount: 1,
          childCount: 0,
          unit: 'шт',
          mixedUnits: false,
          byYear: { '2025': cell(500), '2026': cell(300) },
          delta: lib.computeClientDelta({ '2025': cell(500), '2026': cell(300) }, '2025', '2026', 'net'),
          skuPairCounts: { '2025|2026': { new: 0, lost: 0, growing: 0, falling: 1, stockoutFalling: 0 } },
          children: [],
        },
      ],
    },
  ]

  const falling = lib.transformTreeForView(nodes, {
    baseYear: '2025',
    compareYear: '2026',
    metric: 'net',
    trend: 'falling',
    sort: 'delta_asc',
  })
  assert.equal(falling.length, 2)
  assert.equal(falling[0].id, 'irr')
  assert.equal(falling[0].children.map((c) => c.id).join(','), 'drip')
  assert.equal(falling[1].id, 'unknown')

  // Clicking "+N нових" keeps 'irr' -> 'rot' even though the category itself has sales in both years!
  const withNew = lib.transformTreeForView(nodes, {
    baseYear: '2025',
    compareYear: '2026',
    metric: 'net',
    trend: 'new',
    sort: 'compare_desc',
  })
  assert.equal(withNew.length, 1)
  assert.equal(withNew[0].id, 'irr')
  assert.equal(withNew[0].children.map((c) => c.id).join(','), 'rot')
})

test('formatSharePct, unit normalization, and semicolon CSV formula guard work cleanly', () => {
  assert.equal(lib.formatMetricValue(cell(100, 50, 10), 'qty', { mixedUnits: true }), 'різні од.')
  assert.equal(lib.formatMetricValue(cell(100, 50, 10), 'qty', { mixedUnits: false, unit: '2009' }), '10 шт')
  assert.equal(lib.formatSharePct(-120, 1000), '−12,0%')
  assert.equal(lib.formatSharePct(500, 0), '—')

  // Negative percents MUST NOT be escaped as formulas, while leading-whitespace formulas MUST be escaped!
  assert.equal(lib.escapeCsvCell('-25.5%'), '-25.5%')
  assert.equal(lib.escapeCsvCell('  =SUM(A1)'), "'  =SUM(A1)")

  const byY = { '2025': cell(1000, 400, 10), '2026': cell(750, 300, 10) }
  const d = lib.computeClientDelta(byY, '2025', '2026', 'net')
  const csv = lib.buildYoyCsv({
    years: ['2025', '2026'],
    baseYear: '2025',
    compareYear: '2026',
    metric: 'net',
    nodes: [
      {
        id: 'g1',
        name: '=SUM(A1)',
        depth: 0,
        skuCount: 1,
        directSkuCount: 1,
        childCount: 0,
        unit: '2009',
        mixedUnits: false,
        byYear: byY,
        delta: d,
        children: [],
      },
    ],
    loadedProducts: new Map(),
    grandByYear: byY,
    grandDelta: d,
    grandMixedUnits: false,
    grandUnit: '2009',
  })
  assert.ok(csv.startsWith('\uFEFF'))
  assert.ok(csv.includes(';'))
  assert.ok(csv.includes("'=SUM(A1)"))
  assert.ok(csv.includes(';-25%;'))
  assert.ok(csv.includes(';Падіння'))
  assert.ok(csv.includes(';шт;'))
})

test('URL param sanitizers clamp malformed inputs and CSV honors trend + expandedNodes', () => {
  assert.equal(lib.sanitizeQuarterParam('2', '1'), '2')
  assert.equal(lib.sanitizeQuarterParam('9', '1'), '1')
  assert.equal(lib.sanitizeQuarterParam('abc', '1'), '1')
  assert.equal(lib.sanitizeMonthParam('12', '3'), '12')
  assert.equal(lib.sanitizeMonthParam('0', '3'), '3')
  assert.equal(lib.sanitizeMonthParam('15', '3'), '3')

  const byGrowing = { '2025': cell(100, 40, 1), '2026': cell(200, 80, 2) }
  const byFalling = { '2025': cell(200, 80, 2), '2026': cell(100, 40, 1) }
  const prodsMap = new Map([
    [
      'g1',
      [
        { id: 'p1', catalogId: null, name: 'Зростає', sku: 'S1', brand: 'B1', unit: 'шт', category: 'g1', stock: 5, byYear: byGrowing, delta: lib.computeClientDelta(byGrowing, '2025', '2026', 'net') },
        { id: 'p2', catalogId: null, name: 'Падає', sku: 'S2', brand: 'B1', unit: 'шт', category: 'g1', stock: 0, byYear: byFalling, delta: lib.computeClientDelta(byFalling, '2025', '2026', 'net') },
      ],
    ],
  ])
  const node = {
    id: 'g1',
    name: 'Група',
    depth: 0,
    skuCount: 2,
    directSkuCount: 2,
    childCount: 0,
    unit: 'шт',
    mixedUnits: false,
    byYear: byFalling,
    delta: lib.computeClientDelta(byFalling, '2025', '2026', 'net'),
    children: [],
  }

  // Collapsed node -> products omitted when includeCollapsedProducts is false
  const collapsedCsv = lib.buildYoyCsv({
    years: ['2025', '2026'],
    baseYear: '2025',
    compareYear: '2026',
    metric: 'net',
    trend: 'falling',
    nodes: [node],
    loadedProducts: prodsMap,
    expandedNodes: new Set(),
    grandByYear: byFalling,
    grandDelta: node.delta,
    grandMixedUnits: false,
    grandUnit: 'шт',
  })
  assert.equal(collapsedCsv.includes('Падає'), false)
  assert.equal(collapsedCsv.includes('Зростає'), false)

  // Full export with trend='falling' -> only falling product included!
  const fullFallingCsv = lib.buildYoyCsv({
    years: ['2025', '2026'],
    baseYear: '2025',
    compareYear: '2026',
    metric: 'net',
    trend: 'falling',
    nodes: [node],
    loadedProducts: prodsMap,
    includeCollapsedProducts: true,
    grandByYear: byFalling,
    grandDelta: node.delta,
    grandMixedUnits: false,
    grandUnit: 'шт',
  })
  assert.equal(fullFallingCsv.includes('Падає'), true)
  assert.equal(fullFallingCsv.includes('Зростає'), false)
})

test('resolveMonthStripSelection supports 1-click month, toggle-off, drag ranges, Shift+click, and full year', () => {
  // 1-click from ytd -> single month
  assert.deepEqual(
    lib.resolveMonthStripSelection({
      anchorMonth: 5,
      endMonth: 5,
      shiftKey: false,
      windowMode: 'ytd',
      activeFromMonth: 3,
      activeToMonth: 5,
    }),
    { kind: 'months', fromMonth: 5, toMonth: 5 },
  )

  // Clicking the same active single month toggles back to ytd
  assert.deepEqual(
    lib.resolveMonthStripSelection({
      anchorMonth: 5,
      endMonth: 5,
      shiftKey: false,
      windowMode: 'months',
      activeFromMonth: 5,
      activeToMonth: 5,
    }),
    { kind: 'ytd' },
  )

  // Clicking another month switches cleanly to that single month
  assert.deepEqual(
    lib.resolveMonthStripSelection({
      anchorMonth: 6,
      endMonth: 6,
      shiftKey: false,
      windowMode: 'months',
      activeFromMonth: 5,
      activeToMonth: 5,
    }),
    { kind: 'months', fromMonth: 6, toMonth: 6 },
  )

  // Dragging backwards (May -> March) normalizes to 3..5
  assert.deepEqual(
    lib.resolveMonthStripSelection({
      anchorMonth: 5,
      endMonth: 3,
      shiftKey: false,
      windowMode: 'ytd',
      activeFromMonth: 1,
      activeToMonth: 1,
    }),
    { kind: 'months', fromMonth: 3, toMonth: 5 },
  )

  // Shift+click extends from active start month
  assert.deepEqual(
    lib.resolveMonthStripSelection({
      anchorMonth: 7,
      endMonth: 7,
      shiftKey: true,
      windowMode: 'months',
      activeFromMonth: 4,
      activeToMonth: 4,
    }),
    { kind: 'months', fromMonth: 4, toMonth: 7 },
  )

  // Dragging all 12 months switches cleanly to full year
  assert.deepEqual(
    lib.resolveMonthStripSelection({
      anchorMonth: 1,
      endMonth: 12,
      shiftKey: false,
      windowMode: 'months',
      activeFromMonth: 3,
      activeToMonth: 5,
    }),
    { kind: 'full' },
  )
})
