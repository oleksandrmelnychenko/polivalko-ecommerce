import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import ts from 'typescript'

function loadTs(url, fakeRequire) {
  const source = readFileSync(url, 'utf8')
  const js = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText
  const exportsObj = {}
  runInThisContext(`(exports, require) => { ${js}\n }`)(exportsObj, fakeRequire)
  return exportsObj
}

const permissionStub = {
  PermissionKeys: new Proxy({}, { get: (_, section) => new Proxy({}, { get: (_, key) => `${String(section)}.${String(key)}` }) }),
}
const pageStub = new Proxy({}, { get: (_, prop) => String(prop) })
const iconStub = new Proxy({}, { get: (_, prop) => String(prop) })

const routesMod = loadTs(new URL('./consoleRoutes.ts', import.meta.url), (id) => {
  if (id === '@/shared/auth/permissionKeys') return permissionStub
  if (id === './lazyConsolePages') return pageStub
  throw new Error(`Unexpected require: ${id}`)
})

const navMod = loadTs(new URL('../../features/navigation/lib/navigationModel.ts', import.meta.url), (id) => {
  if (id === '@tabler/icons-react') return iconStub
  if (id === '@/shared/auth/permissionKeys') return permissionStub
  throw new Error(`Unexpected require: ${id}`)
})

const { consoleRoutes, consoleRedirects, redirectTarget } = routesMod
const { NAV_SECTIONS } = navMod

test('moves /settings/navkolo, /finance/tax-profiles, /finance/tax-income, and /partners into redirects', () => {
  assert.equal(consoleRoutes.some((r) => r.path === '/system/navkolo'), true)
  assert.equal(consoleRoutes.some((r) => r.path === '/settings/navkolo'), false)
  assert.equal(consoleRoutes.some((r) => r.path === '/finance/tax-profiles'), false)
  assert.equal(consoleRoutes.some((r) => r.path === '/finance/tax-income'), false)

  const byFrom = new Map(consoleRedirects.map((r) => [r.from, r.to]))
  assert.equal(byFrom.get('/settings/navkolo'), '/system/navkolo')
  assert.equal(byFrom.get('/finance/tax-profiles'), '/finance/organizations')
  assert.equal(byFrom.get('/finance/tax-income'), '/finance/organizations')
  assert.equal(byFrom.get('/partners'), '/finance/partners')

  assert.equal(redirectTarget('/system/navkolo', {}, '?section=store', '#top'), '/system/navkolo?section=store#top')
  assert.equal(redirectTarget('/finance/partners', {}, '?role=supplier', ''), '/finance/partners?role=supplier')
  assert.equal(redirectTarget('/finance/organizations', {}, '?org=fop-1', ''), '/finance/organizations?org=fop-1')
  assert.equal(redirectTarget('/sales/orders/:number', { number: 'PV-101' }, '?print=1', ''), '/sales/orders/PV-101?print=1')
  assert.equal(redirectTarget('/site/pages/:slug', { slug: 'about' }, '', ''), '/site/pages/about')
})

test('resolves every consoleRedirect target to a registered console route', () => {
  const routePaths = new Set(consoleRoutes.map((r) => r.path))
  for (const redirect of consoleRedirects) {
    const targetPath = redirect.to.split('?')[0]
    assert.equal(
      routePaths.has(targetPath),
      true,
      `Redirect ${redirect.from} -> ${redirect.to} points to unregistered path ${targetPath}`,
    )
  }
})

test('allows Settings.ManagePayments on /settings/payments route', () => {
  const route = consoleRoutes.find((r) => r.path === '/settings/payments')
  assert.ok(route)
  assert.equal(route.permissionKey, 'Integration.ViewStatus')
  assert.deepEqual(route.alsoAllowedBy, ['Settings.ManagePayments'])
})

test('restricts /catalog/price-benchmarks to Catalog.RunImport and Catalog.EditProducts', () => {
  const route = consoleRoutes.find((r) => r.path === '/catalog/price-benchmarks')
  assert.ok(route)
  assert.equal(route.permissionKey, 'Catalog.RunImport')
  assert.deepEqual(route.alsoAllowedBy, ['Catalog.EditProducts'])
})

test('keeps every sidebar nav item backed by a registered route with aligned titles', () => {
  const byPath = new Map(consoleRoutes.map((r) => [r.path, r]))
  for (const section of NAV_SECTIONS) {
    for (const item of section.items) {
      const basePath = item.path.split('?')[0]
      const route = byPath.get(basePath)
      assert.ok(route, `Missing route for nav item ${item.id} (${item.path})`)
      if (basePath !== '/finance/partners') {
        assert.equal(route.title, item.label, `Route title drift on ${basePath}: route="${route.title}" vs nav="${item.label}"`)
      }
    }
  }
})
