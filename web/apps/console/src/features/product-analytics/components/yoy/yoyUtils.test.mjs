import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import ts from 'typescript'

const source = readFileSync(new URL('./yoyUtils.ts', import.meta.url), 'utf8')
const js = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS } }).outputText
const lib = {}
runInThisContext(`(exports) => { ${js}\n }`)(lib)

const cell = (net, profit = null, qty = null) => ({
  net,
  gross: Math.max(0, net),
  returns: net < 0 ? Math.abs(net) : 0,
  profit,
  coverage: profit !== null ? 1 : null,
  qty,
  soldQty: qty,
  returnedQty: 0,
  avgPrice: qty && qty > 0 ? net / qty : null,
  lines: 1,
})

test('computeClientDelta handles growing, falling, new, lost, and negative base safely', () => {
  const growing = lib.computeClientDelta({ '2025': cell(1000, 400, 10), '2026': cell(1250, 500, 15) }, '2025', '2026', 'net')
  assert.equal(growing.status, 'growing')
  assert.equal(growing.netAbs, 250)
  assert.equal(growing.netPct, 0.25)
  assert.equal(growing.qtyAbs, 5)
  assert.equal(growing.qtyPct, 0.5)

  const newItem = lib.computeClientDelta({ '2026': cell(450, 200, 3) }, '2025', '2026', 'net')
  assert.equal(newItem.status, 'new')
  assert.equal(newItem.netAbs, 450)
  assert.equal(newItem.netPct, null)
  assert.equal(lib.formatDeltaPct(newItem.netPct, newItem.status), 'Новий')

  const lostItem = lib.computeClientDelta({ '2025': cell(900, 300, 9) }, '2025', '2026', 'net')
  assert.equal(lostItem.status, 'lost')
  assert.equal(lostItem.netAbs, -900)
  assert.equal(lostItem.netPct, -1)
  assert.equal(lib.formatDeltaPct(lostItem.netPct, lostItem.status), 'Зник')

  const negBase = lib.computeClientDelta({ '2025': cell(-100), '2026': cell(200) }, '2025', '2026', 'net')
  assert.equal(negBase.netAbs, 300)
  assert.equal(negBase.netPct, null)
})

test('transformTreeForView filters by trend while keeping ancestor branches and pins unknown last', () => {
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
  // 'irr' is kept because child 'drip' is falling; 'rot' is pruned; 'unknown' is pinned last
  assert.equal(falling.length, 2)
  assert.equal(falling[0].id, 'irr')
  assert.equal(falling[0].children.map((c) => c.id).join(','), 'drip')
  assert.equal(falling[1].id, 'unknown')
})

test('formatMetricValue protects mixed units and buildYoyCsv emits BOM + formula-safe cells', () => {
  assert.equal(lib.formatMetricValue(cell(100, 50, 10), 'qty', { mixedUnits: true }), 'різні од.')
  assert.equal(lib.formatMetricValue(cell(100, 50, 10), 'qty', { mixedUnits: false, unit: 'шт' }), '10 шт')

  const byY = { '2025': cell(1000), '2026': cell(1200) }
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
        unit: 'шт',
        mixedUnits: false,
        byYear: byY,
        delta: d,
        children: [],
      },
    ],
    loadedProducts: new Map(),
    grandByYear: byY,
    grandDelta: d,
  })
  assert.ok(csv.startsWith('\uFEFF'))
  assert.ok(csv.includes("'=SUM(A1)"))
})
