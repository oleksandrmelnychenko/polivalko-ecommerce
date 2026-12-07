import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import ts from 'typescript'

const source = readFileSync(new URL('./navigationModel.ts', import.meta.url), 'utf8')
const js = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText
const model = {}
const iconStub = new Proxy({}, { get: (_, prop) => String(prop) })
const permissionStub = {
  PermissionKeys: new Proxy({}, { get: (_, section) => new Proxy({}, { get: (_, key) => `${String(section)}.${String(key)}` }) }),
}
const fakeRequire = (id) => {
  if (id === '@tabler/icons-react') return iconStub
  if (id === '@/shared/auth/permissionKeys') return permissionStub
  throw new Error(`Unexpected require: ${id}`)
}
runInThisContext(`(exports, require) => { ${js}\n }`)(model, fakeRequire)

const { NAV_SECTIONS, findActive, matchesPath } = model

test('places partners section between warehouse and finance and renames warehouse suppliers to Закупівлі', () => {
  const ids = NAV_SECTIONS.map((s) => s.id)
  const warehouseIdx = ids.indexOf('warehouse')
  const partnersIdx = ids.indexOf('partners')
  const financeIdx = ids.indexOf('finance')
  assert.ok(warehouseIdx >= 0)
  assert.equal(partnersIdx, warehouseIdx + 1)
  assert.equal(financeIdx, partnersIdx + 1)

  const warehouse = NAV_SECTIONS[warehouseIdx]
  const purchases = warehouse.items.find((i) => i.path === '/warehouse/suppliers')
  assert.equal(purchases?.label, 'Закупівлі')

  const finance = NAV_SECTIONS[financeIdx]
  assert.equal(finance.items.some((i) => i.path === '/finance/partners'), false)
})

test('matches query-scoped partner nav items accurately', () => {
  assert.equal(matchesPath('/finance/partners?role=supplier', '/finance/partners', '?role=supplier'), true)
  assert.equal(matchesPath('/finance/partners?role=supplier', '/finance/partners', '?role=supplier&q=test'), true)
  assert.equal(matchesPath('/finance/partners?role=supplier', '/finance/partners', '?role=client'), false)
  assert.equal(matchesPath('/finance/partners?role=supplier', '/finance/partners', ''), false)

  const supplier = findActive(NAV_SECTIONS, '/finance/partners', '?role=supplier')
  assert.equal(supplier?.section.id, 'partners')
  assert.equal(supplier?.item?.id, 'partners-suppliers')

  const client = findActive(NAV_SECTIONS, '/finance/partners', '?role=client&q=abc')
  assert.equal(client?.section.id, 'partners')
  assert.equal(client?.item?.id, 'partners-clients')

  const all = findActive(NAV_SECTIONS, '/finance/partners', '')
  assert.equal(all?.section.id, 'partners')
  assert.equal(all?.item?.id, 'partners-all')

  const detail = findActive(NAV_SECTIONS, '/finance/partners/550e8400-e29b-41d4-a716-446655440000', '?section=balances')
  assert.equal(detail?.section.id, 'partners')
  assert.equal(detail?.item?.id, 'partners-all')

  const docs = findActive(NAV_SECTIONS, '/finance/documents', '')
  assert.equal(docs?.section.id, 'partners')
  assert.equal(docs?.item?.id, 'partners-documents')

  const accounts = findActive(NAV_SECTIONS, '/finance/accounts', '')
  assert.equal(accounts?.section.id, 'finance')
  assert.equal(accounts?.item?.id, 'accounts')
})

test('renames storefront customers to Покупці сайту and removes legacy navkolo from settings sidebar', () => {
  const sales = NAV_SECTIONS.find((s) => s.id === 'sales')
  assert.ok(sales)
  const customers = sales.items.find((i) => i.path === '/sales/customers')
  assert.equal(customers?.label, 'Покупці сайту')

  const settings = NAV_SECTIONS.find((s) => s.id === 'settings')
  assert.ok(settings)
  assert.equal(settings.items.some((i) => i.id === 'navkolo' || i.path === '/settings/navkolo'), false)
  assert.deepEqual(
    settings.items.map((i) => i.id),
    ['shop', 'delivery', 'payments', 'notifications'],
  )

  const directNavkolo = findActive(NAV_SECTIONS, '/settings/navkolo', '')
  assert.equal(directNavkolo?.section.id, 'system')
  assert.equal(directNavkolo?.item?.id, 'navkolo')
})

test('exposes distinct sidebar entries for returns, warehouse operations, balances, catalog import, and navkolo', () => {
  const sales = NAV_SECTIONS.find((s) => s.id === 'sales')
  assert.ok(sales)
  const returnsIdx = sales.items.findIndex((i) => i.id === 'returns')
  const webReturnsIdx = sales.items.findIndex((i) => i.id === 'web-returns')
  assert.ok(returnsIdx >= 0)
  assert.equal(webReturnsIdx, returnsIdx + 1)
  assert.equal(sales.items[returnsIdx].permissionKey, 'Accounting.View')
  assert.equal(sales.items[returnsIdx].alsoAllowedBy, undefined)
  assert.equal(sales.items[webReturnsIdx].path, '/sales/web-returns')
  assert.equal(sales.items[webReturnsIdx].permissionKey, 'Orders.View')
  assert.equal(findActive(NAV_SECTIONS, '/sales/web-returns', '')?.item?.id, 'web-returns')

  const catalog = NAV_SECTIONS.find((s) => s.id === 'catalog')
  assert.ok(catalog)
  const catalogImport = catalog.items.at(-1)
  assert.equal(catalogImport?.id, 'import')
  assert.equal(catalogImport?.path, '/catalog/import')
  assert.equal(catalogImport?.permissionKey, 'Catalog.RunImport')
  assert.equal(findActive(NAV_SECTIONS, '/catalog/import', '')?.item?.id, 'import')

  const warehouse = NAV_SECTIONS.find((s) => s.id === 'warehouse')
  assert.ok(warehouse)
  assert.deepEqual(
    warehouse.items.map((i) => i.id),
    ['stock', 'suppliers', 'incoming', 'supplier-returns', 'inventory', 'income', 'write-offs', 'transfers'],
  )
  assert.equal(findActive(NAV_SECTIONS, '/warehouse/supplier-returns', '')?.item?.id, 'supplier-returns')
  assert.equal(findActive(NAV_SECTIONS, '/warehouse/income', '')?.item?.id, 'income')
  assert.equal(findActive(NAV_SECTIONS, '/warehouse/write-offs', '')?.item?.id, 'write-offs')
  assert.equal(findActive(NAV_SECTIONS, '/warehouse/transfers', '')?.item?.id, 'transfers')

  const finance = NAV_SECTIONS.find((s) => s.id === 'finance')
  assert.ok(finance)
  assert.deepEqual(
    finance.items.map((i) => i.id),
    ['accounts', 'expenses', 'payments', 'balances', 'organizations'],
  )
  assert.equal(finance.items.find((i) => i.id === 'payments')?.label, 'Черга оплат')
  assert.equal(findActive(NAV_SECTIONS, '/finance/balances', '')?.item?.id, 'balances')

  const system = NAV_SECTIONS.find((s) => s.id === 'system')
  assert.ok(system)
  assert.deepEqual(
    system.items.map((i) => i.id),
    ['integrations', 'navkolo', 'staff', 'roles', 'audit'],
  )
})

test('exposes sales reports tab under analytics section gated by Dashboard.View', () => {
  const analytics = NAV_SECTIONS.find((s) => s.id === 'analytics')
  assert.ok(analytics)
  assert.deepEqual(
    analytics.items.map((i) => i.id),
    ['reports', 'business-analytics', 'product-analytics'],
  )
  const reports = analytics.items[0]
  assert.equal(reports.label, 'Звіти')
  assert.equal(reports.path, '/analytics/reports')
  assert.equal(reports.permissionKey, 'Dashboard.View')

  const active = findActive(NAV_SECTIONS, '/analytics/reports', '?preset=week')
  assert.equal(active?.section.id, 'analytics')
  assert.equal(active?.item?.id, 'reports')
})

test('places Звірка цін right under prices in catalog navigation with expected permissions', () => {
  const catalog = NAV_SECTIONS.find((s) => s.id === 'catalog')
  assert.ok(catalog)
  const pricesIdx = catalog.items.findIndex((i) => i.path === '/catalog/prices')
  const benchIdx = catalog.items.findIndex((i) => i.path === '/catalog/price-benchmarks')
  assert.ok(pricesIdx >= 0)
  assert.equal(benchIdx, pricesIdx + 1)
  const item = catalog.items[benchIdx]
  assert.equal(item.label, 'Звірка цін')
  assert.equal(item.permissionKey, 'Catalog.RunImport')
  assert.deepEqual(item.alsoAllowedBy, ['Catalog.EditProducts', 'Catalog.ViewProducts'])

  const active = findActive(NAV_SECTIONS, '/catalog/price-benchmarks', '?workspace=abc')
  assert.equal(active?.section.id, 'catalog')
  assert.equal(active?.item?.id, 'price-benchmarks')
})
