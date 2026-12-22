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

const { NAV_SECTIONS, findActive, isNavItemAllowed, matchesPath } = model

test('old staff grants only expose operational sections, including on the shared mobile menu', () => {
  const compile = (path) => ts.transpileModule(readFileSync(new URL(path, import.meta.url), 'utf8'), {
    compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 },
  }).outputText
  const keys = {}
  const permissions = {}
  runInThisContext(`(exports) => { ${compile('../../../shared/auth/permissionKeys.ts')}\n }`)(keys)
  runInThisContext(`(exports, require) => { ${compile('../../../shared/auth/permissions.ts')}\n }`)(permissions, () => keys)
  const actual = {}
  runInThisContext(`(exports, require) => { ${js}\n }`)(actual, (id) =>
    id === '@/shared/auth/permissionKeys' ? keys : fakeRequire(id),
  )
  const legacy = { isSuperuser: false, permissionKeys: keys.PERMISSION_KEYS.filter(k => ![keys.PermissionKeys.Catalog.AdjustPrices, keys.PermissionKeys.Finance.CreateExpenses,
    keys.PermissionKeys.Accounting.SupplierPurchasing, keys.PermissionKeys.Accounting.Trade, keys.PermissionKeys.Accounting.SupplierMovement].includes(k)) }
  const visible = (user) => actual.NAV_SECTIONS.flatMap((section) => section.items)
    .filter((item) => actual.isNavItemAllowed(item, (key) => permissions.hasPermission(key, user)))
    .map((item) => item.path)
  const manager = visible({ isSuperuser: false, permissionKeys: [...legacy.permissionKeys, keys.PermissionKeys.Catalog.AdjustPrices,
    keys.PermissionKeys.Finance.CreateExpenses, keys.PermissionKeys.Accounting.SupplierPurchasing, keys.PermissionKeys.Accounting.SupplierMovement,
    keys.PermissionKeys.Accounting.Trade] })
  for (const path of ['/sales/invoices', '/sales/outgoing', '/sales/returns', '/warehouse/stock', '/warehouse/incoming',
    '/warehouse/inventory', '/warehouse/write-offs', '/warehouse/transfers', '/warehouse/income', '/warehouse/suppliers', '/warehouse/supplier-returns', '/warehouse/supplier-movement', '/finance/expenses', '/catalog/prices']) {
    assert.ok(manager.includes(path), path)
    assert.ok(!visible(legacy).includes(path), path)
  }
  for (const path of ['/finance/accounts', '/finance/documents', '/analytics/reports', '/analytics/business']) assert.ok(!manager.includes(path), path)
  const staff = visible(legacy)
  const admin = visible({ isSuperuser: true, permissionKeys: [] })
  for (const path of ['/sales/pos', '/sales/orders', '/catalog/products', '/sales/customers']) {
    assert.ok(staff.includes(path), path)
  }
  for (const path of ['/', '/analytics/business', '/analytics/products', '/analytics/reports',
    '/sales/activity', '/catalog/prices', '/warehouse/incoming', '/finance/accounts', '/finance/expenses']) {
    assert.ok(admin.includes(path), path)
    assert.ok(!staff.includes(path), path)
  }
})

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

test('matches query-scoped partner nav items accurately and places Усі документи under finance', () => {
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
  assert.equal(docs?.section.id, 'finance')
  assert.equal(docs?.item?.id, 'documents')

  const accounts = findActive(NAV_SECTIONS, '/finance/accounts', '')
  assert.equal(accounts?.section.id, 'finance')
  assert.equal(accounts?.item?.id, 'accounts')
})

test('renames storefront customers to Покупці сайту and places navkolo at /system/navkolo under system', () => {
  const sales = NAV_SECTIONS.find((s) => s.id === 'sales')
  assert.ok(sales)
  const customers = sales.items.find((i) => i.path === '/sales/customers')
  assert.equal(customers?.label, 'Покупці сайту')

  const settings = NAV_SECTIONS.find((s) => s.id === 'settings')
  assert.ok(settings)
  assert.equal(settings.items.some((i) => i.id === 'navkolo' || i.path === '/settings/navkolo'), false)
  assert.deepEqual(
    settings.items.map((i) => i.id),
    ['shop', 'delivery', 'settings-payments', 'notifications'],
  )

  const directNavkolo = findActive(NAV_SECTIONS, '/system/navkolo', '')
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
  assert.equal(sales.items[returnsIdx].label, 'Повернення покупців')
  assert.equal(sales.items[returnsIdx].permissionKey, 'Accounting.Trade')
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
    ['stock', 'suppliers', 'supplier-movement', 'incoming', 'supplier-returns', 'inventory', 'income', 'write-offs', 'transfers'],
  )
  assert.equal(findActive(NAV_SECTIONS, '/warehouse/supplier-returns', '')?.item?.id, 'supplier-returns')
  assert.equal(findActive(NAV_SECTIONS, '/warehouse/income', '')?.item?.id, 'income')
  assert.equal(findActive(NAV_SECTIONS, '/warehouse/write-offs', '')?.item?.id, 'write-offs')
  assert.equal(findActive(NAV_SECTIONS, '/warehouse/transfers', '')?.item?.id, 'transfers')

  const finance = NAV_SECTIONS.find((s) => s.id === 'finance')
  assert.ok(finance)
  assert.deepEqual(
    finance.items.map((i) => i.id),
    ['accounts', 'expenses', 'payments', 'balances', 'documents', 'organizations'],
  )
  assert.equal(finance.items.find((i) => i.id === 'payments')?.label, 'Черга оплат')
  assert.equal(findActive(NAV_SECTIONS, '/finance/balances', '')?.item?.id, 'balances')
  assert.equal(finance.items.find((i) => i.id === 'organizations')?.matchPaths, undefined)

  const system = NAV_SECTIONS.find((s) => s.id === 'system')
  assert.ok(system)
  assert.deepEqual(
    system.items.map((i) => i.id),
    ['integrations', 'navkolo', 'staff', 'roles', 'audit'],
  )
  assert.equal(system.items.find((i) => i.id === 'navkolo')?.path, '/system/navkolo')
})

test('uses unique icons across all sidebar navigation items', () => {
  const seen = new Map()
  for (const section of NAV_SECTIONS) {
    for (const item of section.items) {
      assert.equal(
        seen.has(item.icon),
        false,
        `Duplicate icon ${item.icon} shared by ${seen.get(item.icon)} and ${item.id}`,
      )
      seen.set(item.icon, item.id)
    }
  }
})

test('ensures every nav section and item has clean unique ids, labels, and root-relative paths', () => {
  const sectionIds = new Set()
  const itemIds = new Set()
  const itemPaths = new Set()

  for (const section of NAV_SECTIONS) {
    assert.ok(section.id.trim().length > 0 && section.id === section.id.trim())
    assert.ok(section.label.trim().length > 0 && section.label === section.label.trim())
    assert.equal(sectionIds.has(section.id), false, `Duplicate section id: ${section.id}`)
    sectionIds.add(section.id)
    assert.ok(section.items.length > 0, `Empty section: ${section.id}`)

    for (const item of section.items) {
      assert.ok(item.id.trim().length > 0 && item.id === item.id.trim())
      assert.ok(item.label.trim().length > 0 && item.label === item.label.trim())
      assert.ok(item.path.startsWith('/'), `Path must start with "/": ${item.path}`)
      assert.equal(item.path.includes('//'), false, `Double slash in path: ${item.path}`)
      assert.equal(itemIds.has(item.id), false, `Duplicate item id: ${item.id}`)
      assert.equal(itemPaths.has(item.path), false, `Duplicate item path: ${item.path}`)
      itemIds.add(item.id)
      itemPaths.add(item.path)
    }
  }
})

test('allows /settings/payments for Settings.ManagePayments as well as Integration.ViewStatus', () => {
  const settings = NAV_SECTIONS.find((s) => s.id === 'settings')
  const payments = settings?.items.find((i) => i.path === '/settings/payments')
  assert.ok(payments)
  assert.equal(isNavItemAllowed(payments, (key) => key === 'Settings.ManagePayments'), true)
  assert.equal(isNavItemAllowed(payments, (key) => key === 'Integration.ViewStatus'), true)
  assert.equal(isNavItemAllowed(payments, () => false), false)
})

test('exposes sales reports tab under analytics section gated by Dashboard.View', () => {
  const ids = NAV_SECTIONS.map((s) => s.id)
  const salesIdx = ids.indexOf('sales')
  const analyticsIdx = ids.indexOf('analytics')
  assert.ok(salesIdx >= 0)
  assert.equal(analyticsIdx, salesIdx + 1)

  const analytics = NAV_SECTIONS[analyticsIdx]
  assert.ok(analytics)
  assert.deepEqual(
    analytics.items.map((i) => i.id),
    ['reports', 'organic', 'business-analytics', 'product-analytics'],
  )
  const reports = analytics.items[0]
  assert.equal(reports.label, 'Звіти')
  assert.equal(reports.path, '/analytics/reports')
  assert.equal(reports.permissionKey, 'Dashboard.View')

  const active = findActive(NAV_SECTIONS, '/analytics/reports', '?preset=week')
  assert.equal(active?.section.id, 'analytics')
  assert.equal(active?.item?.id, 'reports')
})

test('organic search requires both catalog and analytics access', () => {
  const item = NAV_SECTIONS.find(s => s.id === 'analytics').items.find(i => i.id === 'organic')
  assert.equal(item.path, '/analytics/organic')
  const keys = ['Analytics.ViewProducts', 'Catalog.ViewProducts']
  for (const key of keys) assert.equal(isNavItemAllowed(item, value => value === key), false)
  assert.equal(isNavItemAllowed(item, value => keys.includes(value)), true)
})

test('keeps Ціни, Акції and Звірка цін together with their respective catalog permissions', () => {
  const catalog = NAV_SECTIONS.find((s) => s.id === 'catalog')
  assert.ok(catalog)
  const pricesIdx = catalog.items.findIndex((i) => i.path === '/catalog/prices')
  const benchIdx = catalog.items.findIndex((i) => i.path === '/catalog/price-benchmarks')
  assert.ok(pricesIdx >= 0)
  const promotions = catalog.items[pricesIdx + 1]
  assert.equal(promotions.path, '/catalog/promotions')
  assert.equal(promotions.label, 'Акції')
  assert.equal(promotions.permissionKey, 'Catalog.ViewProducts')
  assert.equal(benchIdx, pricesIdx + 2)
  const item = catalog.items[benchIdx]
  assert.equal(item.label, 'Звірка цін')
  assert.equal(item.permissionKey, 'Analytics.ViewProducts')
  assert.equal(item.alsoAllowedBy, undefined)
  assert.equal(isNavItemAllowed(item, (key) => key === 'Analytics.ViewProducts'), true)
  assert.equal(isNavItemAllowed(item, (key) => key === 'Catalog.RunImport'), false)
  assert.equal(isNavItemAllowed(item, (key) => key === 'Catalog.EditProducts'), false)
  assert.equal(isNavItemAllowed(item, (key) => key === 'Catalog.ViewProducts'), false)

  const active = findActive(NAV_SECTIONS, '/catalog/price-benchmarks', '?workspace=abc')
  assert.equal(active?.section.id, 'catalog')
  assert.equal(active?.item?.id, 'price-benchmarks')
})
