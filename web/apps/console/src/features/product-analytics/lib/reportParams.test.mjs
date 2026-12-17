import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import ts from 'typescript'

const source = readFileSync(new URL('./reportParams.ts', import.meta.url), 'utf8')
const js = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS } }).outputText
const lib = {}
runInThisContext(`(exports) => { ${js}\n }`)(lib)

const next = (address, tab, changes) => lib.nextReportParams(new URLSearchParams(address), tab, changes).toString()

test('a year chosen in a yearly report does not follow into the other sections or come back from them', () => {
  assert.equal(next('tab=invoices&year=2025', 'invoices', { tab: 'overview', horizon: '' }), 'tab=overview')
  assert.equal(next('tab=markets&year=2025', 'markets', { tab: 'winter', horizon: '' }), 'tab=winter')
  assert.equal(next('tab=overview&year=2025', 'overview', { tab: 'markets', horizon: '' }), 'tab=markets')
})

test('the year passes between the reconciliation and the buyer map', () => {
  assert.equal(next('tab=invoices&year=2025', 'invoices', { tab: 'markets', horizon: '' }), 'tab=markets&year=2025')
  assert.equal(next('tab=markets&year=2025&region=UA32&source=documents', 'markets', { tab: 'invoices', horizon: '' }),
    'tab=invoices&year=2025')
})

test('choosing a year inside a yearly report keeps it', () => {
  assert.equal(next('tab=invoices', 'invoices', { tab: 'invoices', year: '2024' }), 'tab=invoices&year=2024')
})

test('a section left behind takes its own filters with it', () => {
  assert.equal(next('tab=markets&region=UA32&source=online&metric=count&carrier=np&partnerSearch=abc&partnerPage=2', 'markets', { tab: 'overview' }), 'tab=overview')
  assert.equal(next('tab=winter&season=2025&week=3&partner=p1', 'winter', { tab: 'offers' }), 'tab=offers')
  assert.equal(next('tab=demand&kind=category', 'demand', { tab: 'forecast' }), 'tab=forecast')
  assert.equal(
    next('tab=yoy&window=months&fromMonth=3&toMonth=5&baseYear=2024&compareYear=2026&metric=profit&trend=falling&brand=Hunter&origin=web&stockout=1&priceUpQtyDown=1&groupBy=brand&mix=1&search=hunter', 'yoy', { tab: 'overview' }),
    'tab=overview',
  )
  assert.equal(
    next('tab=overview&from=2025-01-01&to=2025-12-31&category=c1&product=p1&org=o1&store=s1', 'overview', { tab: 'yoy' }),
    'tab=yoy&org=o1&store=s1',
  )
})

test('a filter change stays in the section and returns to the first page', () => {
  assert.equal(next('tab=assortment&page=3&store=s1', 'assortment', { category: 'c1' }), 'tab=assortment&store=s1&category=c1')
  assert.equal(next('tab=assortment&page=3', 'assortment', { page: '4' }), 'tab=assortment&page=4')
  assert.equal(next('tab=assortment&store=s1', 'assortment', { store: '' }), 'tab=assortment')
})

test('switching to offers drops multi-year report range params and switching to overview drops hidden search', () => {
  assert.equal(
    next('tab=overview&from=2022-01-01&to=2026-12-09', 'overview', { tab: 'offers' }),
    'tab=offers',
  )
  assert.equal(
    next('tab=assortment&from=2022-01-01&to=2026-12-09&sort=sold_desc&page=2', 'assortment', { tab: 'offers' }),
    'tab=offers',
  )
  assert.equal(
    next('tab=assortment&search=pipe&sort=sold_desc&page=2', 'assortment', { tab: 'overview' }),
    'tab=overview',
  )
  assert.equal(
    next('tab=demand&search=pipe&kind=category', 'demand', { tab: 'overview' }),
    'tab=overview',
  )
  assert.equal(
    next('tab=forecast&horizon=12', 'forecast', { tab: 'demand' }),
    'tab=demand',
  )
})

test('FORECAST_SORTS matches backend-supported demand forecast sort keys', () => {
  for (const key of ['order_desc', 'name_asc', 'name_desc', 'sku_asc', 'sku_desc', 'forecast_desc', 'relevance']) {
    assert.ok(lib.FORECAST_SORTS.has(key), `expected ${key} in FORECAST_SORTS`)
  }
  assert.equal(lib.FORECAST_SORTS.has('reason_asc'), false)
  assert.equal(lib.FORECAST_SORTS.has('forecast_asc'), false)
})

test('supplier survives switching reports and changing it restarts pagination', () => {
  const params = new URLSearchParams(next('supplier=partner1&page=4', 'overview', { tab: 'yoy' }))
  assert.equal(params.get('supplier'), 'partner1')
  const changed = new URLSearchParams(next('tab=assortment&supplier=partner1&page=4', 'assortment', { supplier: 'partner2' }))
  assert.equal(changed.get('supplier'), 'partner2')
  assert.equal(changed.has('page'), false)
})
