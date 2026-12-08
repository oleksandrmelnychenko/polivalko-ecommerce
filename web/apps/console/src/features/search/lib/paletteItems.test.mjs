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

const iconStub = new Proxy({}, { get: (_, prop) => String(prop) })

const amount = (fractions) =>
  new Intl.NumberFormat('uk-UA', { minimumFractionDigits: fractions, maximumFractionDigits: 2 })

function formatPriceStub(value) {
  const n = Number(value)
  return `${amount(Number.isInteger(n) ? 0 : 2).format(n)}\u00a0₴`
}

const paletteMod = loadTs(new URL('./paletteItems.ts', import.meta.url), (id) => {
  if (id === '@tabler/icons-react') return iconStub
  if (id === '@polivalko/shared/lib/format') {
    return {
      formatDateTime: (v) => String(v),
      formatMoney: (v) => formatPriceStub(typeof v === 'object' && v ? v.value : v),
      formatPrice: formatPriceStub,
    }
  }
  if (id === '@polivalko/shared/lib/labels') {
    return { orderStatusLabel: { new: 'Нове' } }
  }
  if (id === '@polivalko/shared/lib/searchEngine') {
    return {
      searchRecords: (items, term, { fields, limit = 20 }) => {
        const needle = term.toLowerCase()
        return items
          .filter((item) =>
            fields.some((f) => {
              const value = f.value(item)
              return typeof value === 'string' && value.toLowerCase().includes(needle)
            }),
          )
          .slice(0, limit)
          .map((item) => ({ item }))
      },
    }
  }
  throw new Error(`Unexpected require: ${id}`)
})

const { formatDocumentTotal, paletteGroups } = paletteMod

const sampleSections = [
  {
    id: 'sales',
    label: 'Продажі',
    items: [
      { id: 'orders', label: 'Замовлення', path: '/sales/orders', icon: 'IconShoppingBag' },
      { id: 'customers', label: 'Покупці сайту', path: '/sales/customers', icon: 'IconUsers' },
    ],
  },
  {
    id: 'partners',
    label: 'Контрагенти',
    items: [
      { id: 'partners-suppliers', label: 'Постачальники', path: '/finance/partners?role=supplier', icon: 'IconBriefcase' },
    ],
  },
  {
    id: 'system',
    label: 'Система',
    items: [
      { id: 'navkolo', label: 'Навколо', path: '/system/navkolo', icon: 'IconCloudDownload' },
    ],
  },
]

test('uses clean section labels instead of raw internal URLs for nav subtitles', () => {
  const emptyGroups = paletteGroups('', sampleSections, null)
  assert.equal(emptyGroups.length, 3)
  assert.equal(emptyGroups[1].items[0].sub, 'Контрагенти')
  assert.equal(emptyGroups[2].items[0].sub, 'Система')
  for (const group of emptyGroups) {
    for (const item of group.items) {
      assert.equal(item.sub.includes('/'), false, `Raw path leaked into subtitle: ${item.sub}`)
      assert.equal(item.sub.includes('?'), false, `Raw query leaked into subtitle: ${item.sub}`)
    }
  }

  const queryGroups = paletteGroups('пост', sampleSections, { orders: [], products: [], customers: [] })
  const navGroup = queryGroups.find((g) => g.title === 'Розділи консолі')
  assert.ok(navGroup)
  assert.equal(navGroup.items[0].title, 'Постачальники')
  assert.equal(navGroup.items[0].sub, 'Контрагенти')
})

test('routes customer hits to /sales/customers when allowed and falls back to /sales/orders otherwise', () => {
  const result = {
    orders: [],
    products: [],
    customers: [{ name: 'Іван Петренко', phone: '+380991112233', orders: 4 }],
  }

  const withCustomers = paletteGroups('099', sampleSections, result, {
    canViewCustomers: true,
    canViewOrders: false,
  })
  const customerItem = withCustomers.find((g) => g.title === 'Покупці')?.items[0]
  assert.equal(customerItem?.href, '/sales/customers?q=%2B380991112233')

  const ordersOnly = paletteGroups('099', sampleSections, result, {
    canViewCustomers: false,
    canViewOrders: true,
  })
  const fallbackItem = ordersOnly.find((g) => g.title === 'Покупці')?.items[0]
  assert.equal(fallbackItem?.href, '/sales/orders?q=%2B380991112233')

  const neither = paletteGroups('099', sampleSections, result, {
    canViewCustomers: false,
    canViewOrders: false,
  })
  assert.equal(neither.some((g) => g.title === 'Покупці'), false)
})

test('formats accounting document totals with Ukrainian locale currency formatting', () => {
  assert.equal(formatDocumentTotal('12345.5'), formatPriceStub(12345.5))
  assert.equal(formatDocumentTotal('1200'), formatPriceStub(1200))
  assert.equal(formatDocumentTotal('987,25'), formatPriceStub(987.25))
  assert.equal(formatDocumentTotal(''), undefined)
  assert.equal(formatDocumentTotal(null), undefined)

  const groups = paletteGroups(
    'РН',
    sampleSections,
    {
      orders: [],
      products: [],
      customers: [],
      documents: [
        { id: 'doc-1', entityType: 'invoice', kind: 'Надходження', number: 'РН-42', day: '2026-12-07', partnerTitle: 'ТОВ Полив', total: '12345.5', status: 'posted' },
        { id: 'doc-2', entityType: 'invoice', kind: 'Надходження', number: 'РН-43', day: '2026-12-07', partnerTitle: 'ТОВ Полив', total: null, status: 'draft' },
      ],
    },
  )
  const docItems = groups.find((g) => g.title === 'Документи обліку')?.items
  assert.equal(docItems?.length, 2)
  assert.equal(docItems?.[0].side, formatPriceStub(12345.5))
  assert.equal(docItems?.[0].sideIsMoney, true)
  assert.equal(docItems?.[1].side, undefined)
  assert.equal(docItems?.[1].sideIsMoney, false)
})

test('marks only the active nav item whose pathname matches the current location', () => {
  const onOrders = paletteGroups('', sampleSections, null, {
    activeNavId: 'orders',
    currentPathname: '/sales/orders',
  })
  const ordersItem = onOrders[0].items.find((i) => i.key === 'nav-orders')
  const customersItem = onOrders[0].items.find((i) => i.key === 'nav-customers')
  assert.equal(ordersItem?.current, true)
  assert.equal(customersItem?.current, false)

  const onOrderDetail = paletteGroups('', sampleSections, null, {
    activeNavId: 'orders',
    currentPathname: '/sales/orders/PV-100',
  })
  assert.equal(onOrderDetail[0].items.find((i) => i.key === 'nav-orders')?.current, false)

  const onSuppliers = paletteGroups('', sampleSections, null, {
    activeNavId: 'partners-suppliers',
    currentPathname: '/finance/partners',
  })
  assert.equal(onSuppliers[1].items[0].current, true)
})
