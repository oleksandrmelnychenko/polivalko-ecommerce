import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import ts from 'typescript'

const require = createRequire(import.meta.url)

function loadTsModule(relPath, mocks = {}) {
  const source = readFileSync(new URL(relPath, import.meta.url), 'utf8')
  const { outputText } = ts.transpileModule(source, {
    compilerOptions: {
      module: ts.ModuleKind.CommonJS,
      jsx: ts.JsxEmit.ReactJSX,
      target: ts.ScriptTarget.ES2022,
    },
  })
  const mod = { exports: {} }
  const customRequire = (name) => {
    if (name in mocks) return mocks[name]
    if (name.endsWith('.css')) return {}
    if (name === '@mantine/core' || name === '@tabler/icons-react' || name === 'react-router-dom') {
      return new Proxy({}, { get: () => () => null })
    }
    if (name.startsWith('@/') || name.startsWith('./') || name.startsWith('../') || name.startsWith('@polivalko/')) {
      return new Proxy({}, { get: () => () => null })
    }
    return require(name)
  }
  runInThisContext(`(exports, require, module) => { ${outputText}\n }`)(mod.exports, customRequire, mod)
  return { exports: mod.exports, source }
}

const accountingDateUtils = (() => {
  const source = readFileSync(new URL('./lib/accountingDateUtils.ts', import.meta.url), 'utf8')
  const { outputText } = ts.transpileModule(source, {
    compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 },
  })
  const out = {}
  runInThisContext(`(exports) => { ${outputText}\n }`)(out)
  return out
})()

const apiMock = {
  ACCOUNTING_DOCUMENT_CHANGED: 'accounting-document-changed',
  currencyLabel: (currency) => (currency ? ({ '980': 'грн', UAH: 'грн', '840': 'USD', '978': 'EUR' }[currency] ?? currency) : ''),
  kindName: () => 'Документ',
  money: (v) => String(v ?? '—'),
  read: async () => ({ response: { ok: true }, data: null }),
  remove: async () => ({ response: { ok: true } }),
  save: async () => ({ response: { ok: true } }),
  statusNames: {
    active: 'Активний',
    deactivated: 'Деактивований',
    deleted: 'Видалений',
    draft: 'Чернетка',
    posted: 'Проведено',
    cancelled: 'Скасовано',
  },
  txKindLabels: {
    income: 'Внесення',
    expense: 'Витрата',
    transfer_in: 'Переказ (вхідний)',
    transfer_out: 'Переказ (вихідний)',
    invoice_payment: 'Оплата документа',
    order_payment: 'Оплата замовлення',
    order_refund: 'Повернення замовлення',
  },
  useRegister: () => ({ status: 'ready', data: null, reload: () => {} }),
}

// --- printDocuments.ts tests (P2 #18 + #24 reconciliation act rendering) ---

test('printDocuments: shouldRenderPaymentQr suppresses QR on cancelled status and missing IBAN', () => {
  const { exports: pd } = loadTsModule('./printDocuments.ts', {
    '@/shared/lib/barcodes': {
      printHtmlDocument: () => {},
      renderNbuPaymentQrSvg: async () => '<svg>QR</svg>',
    },
    '@/shared/lib/moneyWordsUk': { uahInWords: (n) => `${n} грн` },
    './api': apiMock,
  })
  assert.equal(pd.shouldRenderPaymentQr('cancelled', 'UA1234567890'), false)
  assert.equal(pd.shouldRenderPaymentQr('issued', null), false)
  assert.equal(pd.shouldRenderPaymentQr('issued', '   '), false)
  assert.equal(pd.shouldRenderPaymentQr('issued', 'UA1234567890'), true)
  assert.equal(pd.shouldRenderPaymentQr('posted', 'UA1234567890'), true)
})

test('printDocuments: printPaymentBill and printAccountingDocument omit NBU QR when cancelled', async () => {
  let qrCalls = 0
  let lastHtml = ''
  const { exports: pd } = loadTsModule('./printDocuments.ts', {
    '@/shared/lib/barcodes': {
      printHtmlDocument: (html) => {
        lastHtml = html
      },
      renderNbuPaymentQrSvg: async () => {
        qrCalls += 1
        return '<svg>LIVE-QR</svg>'
      },
    },
    '@/shared/lib/moneyWordsUk': { uahInWords: (n) => `${n} грн` },
    './api': apiMock,
  })

  const org = {
    orgId: 'org-1',
    title: 'ФОП Тест',
    fullName: 'ФОП Тест',
    taxId: '1234567890',
    iban: 'UA213223130000026007233566001',
    bankName: 'ПриватБанк',
    address: null,
    phone: null,
    email: null,
    signatory: null,
    vatNote: 'Без ПДВ',
  }

  await pd.printPaymentBill(
    {
      number: 'РХ-1',
      day: '2026-05-01',
      status: 'cancelled',
      organization: 'ФОП Тест',
      buyerName: 'Покупець',
      total: 1000,
      lines: [{ position: 1, title: 'Товар', unit: 'шт', quantity: 1, price: 1000, total: 1000 }],
    },
    org,
  )
  assert.equal(qrCalls, 0)
  assert.doesNotMatch(lastHtml, /LIVE-QR/)
  assert.match(lastHtml, /рахунок скасовано/)

  await pd.printPaymentBill(
    {
      number: 'РХ-2',
      day: '2026-05-01',
      status: 'issued',
      organization: 'ФОП Тест',
      buyerName: 'Покупець',
      total: 1000,
      lines: [{ position: 1, title: 'Товар', unit: 'шт', quantity: 1, price: 1000, total: 1000 }],
    },
    org,
  )
  assert.equal(qrCalls, 1)
  assert.match(lastHtml, /LIVE-QR/)

  await pd.printAccountingDocument(
    {
      document: {
        id: 'doc-1',
        entityType: 'invoice',
        kind: 'out',
        number: 'ВН-1',
        sourceId: 'ВН-1',
        day: '2026-05-01',
        status: 'cancelled',
        amount: '500.00',
        organization: 'ФОП Тест',
        partnerTitle: 'Покупець',
        currency: 'UAH',
      },
      lines: [],
      parents: [],
    },
    'bill',
    org,
  )
  assert.equal(qrCalls, 1)
  assert.doesNotMatch(lastHtml, /LIVE-QR/)
})

test('printDocuments: buildPartnerReconciliationActHtml renders opening balance, currency, and exact closing', () => {
  const { exports: pd } = loadTsModule('./printDocuments.ts', {
    '@/shared/lib/barcodes': { printHtmlDocument: () => {}, renderNbuPaymentQrSvg: async () => '' },
    '@/shared/lib/moneyWordsUk': { uahInWords: (n) => `WORDS:${n}` },
    './api': apiMock,
  })

  const uahHtml = pd.buildPartnerReconciliationActHtml({
    partnerTitle: 'ТОВ Постачальник',
    org: null,
    organizationTitle: 'ФОП Іванов',
    periodLabel: '2026-04-01 — 2026-04-30',
    currency: 'UAH',
    openingBalance: -500.1,
    showOpeningRow: true,
    rows: [
      { day: '2026-04-05', title: 'Оплата постачальнику', debit: 200.05, credit: 0 },
      { day: '2026-04-10', title: 'Прибуткова № 7', debit: 0, credit: 100.2 },
    ],
  })
  assert.match(uahHtml, /Сальдо на початок періоду/)
  assert.match(uahHtml, /ФОП Іванов/)
  assert.match(uahHtml, /Сальдо на користь контрагента/)
  assert.match(uahHtml, /400,25 грн/)
  assert.match(uahHtml, /WORDS:400\.25/)

  const usdHtml = pd.buildPartnerReconciliationActHtml({
    partnerTitle: 'Supplier EU',
    org: null,
    organizationTitle: 'ФОП Іванов',
    periodLabel: 'За весь період',
    currency: 'USD',
    openingBalance: 0,
    rows: [{ day: '2026-04-10', title: 'Invoice #1', debit: 150, credit: 0 }],
  })
  assert.match(usdHtml, /150,00 USD/)
  assert.doesNotMatch(usdHtml, /WORDS:/)
})

// --- PartnerDocuments.tsx tests (P1 #24) ---

test('PartnerDocuments: buildReconciliationPath and buildReconciliationActParams scope org and currency cleanly', () => {
  const { exports: pd } = loadTsModule('./PartnerDocuments.tsx', {
    './lib/accountingSearch': accountingDateUtils,
    './api': apiMock,
  })

  assert.equal(pd.buildReconciliationPath('p-1', '', ''), 'partners/p-1/reconciliation')
  assert.equal(
    pd.buildReconciliationPath('p-1', '2026-01-01', '2026-03-31'),
    'partners/p-1/reconciliation?from=2026-01-01&to=2026-03-31',
  )

  const reqs = [
    { orgId: 'org-a', title: 'ФОП А', fullName: 'ФОП А Повна', iban: 'UA1' },
    { orgId: 'org-b', title: 'ФОП Б', fullName: 'ФОП Б Повна', iban: 'UA2' },
  ]
  const reconciliation = {
    partnerId: 'p-1',
    partnerTitle: 'Постачальник 1',
    from: '2026-01-01',
    to: '2026-03-31',
    sections: [
      {
        orgId: 'org-b',
        organization: 'ФОП Б',
        currency: 'USD',
        openingBalance: '-120.50',
        totalDebit: '50.00',
        totalCredit: '0.00',
        closingBalance: '-70.50',
        rows: [{ day: '2026-02-01', title: 'Оплата постачальнику', debit: '50.00', credit: '0.00' }],
      },
      {
        orgId: null,
        organization: 'Невідома організація',
        currency: 'UAH',
        openingBalance: '0.00',
        totalDebit: '10.00',
        totalCredit: '0.00',
        closingBalance: '10.00',
        rows: [],
      },
    ],
  }

  const matched = pd.buildReconciliationActParams(reconciliation, reconciliation.sections[0], reqs)
  assert.equal(matched.org?.orgId, 'org-b')
  assert.equal(matched.currency, 'USD')
  assert.equal(matched.openingBalance, -120.5)
  assert.equal(matched.showOpeningRow, true)
  assert.deepEqual(matched.rows, [{ day: '2026-02-01', title: 'Оплата постачальнику', debit: 50, credit: 0 }])

  // Unmatched org must NOT fall back to reqs[0] (wrong FOP's IBAN/EDRPOU)
  const unmatched = pd.buildReconciliationActParams(reconciliation, reconciliation.sections[1], reqs)
  assert.equal(unmatched.org, null)
  assert.equal(unmatched.organizationTitle, 'Невідома організація')
})

// --- ProductHistory.tsx tests (P1 #6 frontend) ---

test('ProductHistory: buildProductHistoryQueryParams forwards server filter/sort params and drops invalid/default noise', () => {
  const { exports: ph, source } = loadTsModule('./ProductHistory.tsx', {
    './lib/accountingSearch': accountingDateUtils,
    './api': apiMock,
  })

  // Confirm client-side single-page filtering was removed
  assert.equal(source.includes('searchRecords'), false)

  const p1 = ph.buildProductHistoryQueryParams(
    new URLSearchParams({
      account: 'polivalko-native',
      productRef: 'prod-123',
      q: '  ВН-42 ',
      from: '2026-05-10',
      to: '2026-05-01', // reversed -> normalized
      status: 'posted',
      sort: 'day_asc',
      page: '3',
      stray: 'ignored',
    }),
  )
  assert.equal(p1.get('account'), 'polivalko-native')
  assert.equal(p1.get('productRef'), 'prod-123')
  assert.equal(p1.get('q'), 'ВН-42')
  assert.equal(p1.get('from'), '2026-05-01')
  assert.equal(p1.get('to'), '2026-05-10')
  assert.equal(p1.get('status'), 'posted')
  assert.equal(p1.get('sort'), 'day_asc')
  assert.equal(p1.get('page'), '3')
  assert.equal(p1.has('stray'), false)

  const p2 = ph.buildProductHistoryQueryParams(
    new URLSearchParams({
      account: 'polivalko-native',
      productRef: 'prod-123',
      status: 'bogus',
      sort: 'day_desc',
      page: '1',
    }),
  )
  assert.equal(p2.has('status'), false)
  assert.equal(p2.has('sort'), false)
  assert.equal(p2.has('page'), false)
})

// --- ExpensesPage.tsx tests (P1 #25 + P2 #11) ---

test('ExpensesPage: computeExpenseTableFooter reflects visible rows when filtered and report totals when unfiltered', () => {
  const { exports: ep } = loadTsModule('./ExpensesPage.tsx', {
    './lib/accountingSearch': accountingDateUtils,
    './api': apiMock,
    './MoneyAccounts': { groupMoneyAccountOptions: () => [] },
  })

  const allRows = [
    { transactionCount: 2, monthlyPlan: '10000.00', actual: '8000.50', isArchived: false },
    { transactionCount: 3, monthlyPlan: '5000.00', actual: '2000.50', isArchived: false },
    { transactionCount: 1, monthlyPlan: '999.00', actual: '1000.00', isArchived: true },
  ]

  // Unfiltered keeps report effectivePlan override & 100%
  const unfiltered = ep.computeExpenseTableFooter({
    visibleRows: allRows,
    allRows,
    isFiltered: false,
    reportTotal: '11001.00',
    reportPlan: '20000.00',
  })
  assert.deepEqual(unfiltered, {
    transactionCount: 6,
    planTotal: '20000.00',
    actualTotal: '11001.00',
    shareText: '100%',
  })

  // Filtered sums only matching rows (excluding archived plan) and computes % of total
  const filtered = ep.computeExpenseTableFooter({
    visibleRows: [allRows[0], allRows[2]],
    allRows,
    isFiltered: true,
    reportTotal: '11001.00',
    reportPlan: '20000.00',
  })
  assert.deepEqual(filtered, {
    transactionCount: 3,
    planTotal: '10000.00',
    actualTotal: '9000.50',
    shareText: '81.8%',
  })

  // Zero search matches produce zero footer, not full totals
  const empty = ep.computeExpenseTableFooter({
    visibleRows: [],
    allRows,
    isFiltered: true,
    reportTotal: '11001.00',
    reportPlan: '20000.00',
  })
  assert.deepEqual(empty, {
    transactionCount: 0,
    planTotal: '0.00',
    actualTotal: '0.00',
    shareText: '—',
  })
})

test('ExpensesPage: computeSwapCategoryOrders swaps distinct orders and resolves tied sortOrder in both directions', () => {
  const { exports: ep } = loadTsModule('./ExpensesPage.tsx', {
    './lib/accountingSearch': accountingDateUtils,
    './api': apiMock,
    './MoneyAccounts': { groupMoneyAccountOptions: () => [] },
  })

  const applyAndSort = (list, updates) => {
    const map = new Map(updates.map((u) => [u.item.id, u.sortOrder]))
    return list
      .map((item) => ({ ...item, sortOrder: map.get(item.id) ?? item.sortOrder }))
      .sort((a, b) => a.sortOrder - b.sortOrder || a.id.localeCompare(b.id))
  }

  // Distinct orders: simple 2-item swap
  const distinct = [
    { id: 'a', sortOrder: 10 },
    { id: 'b', sortOrder: 20 },
    { id: 'c', sortOrder: 30 },
  ]
  const swapDistinct = ep.computeSwapCategoryOrders(distinct, 1, -1)
  assert.equal(swapDistinct.length, 2)
  assert.deepEqual(
    applyAndSort(distinct, swapDistinct).map((x) => x.id),
    ['b', 'a', 'c'],
  )

  // Tied orders (all 0): move up (delta = -1)
  const tied = [
    { id: 'a', sortOrder: 0 },
    { id: 'b', sortOrder: 0 },
    { id: 'c', sortOrder: 0 },
  ]
  const moveUp = ep.computeSwapCategoryOrders(tied, 1, -1)
  assert.deepEqual(
    applyAndSort(tied, moveUp).map((x) => x.id),
    ['b', 'a', 'c'],
  )

  // Tied orders (all 0): move down (delta = +1)
  const moveDown = ep.computeSwapCategoryOrders(tied, 0, 1)
  assert.deepEqual(
    applyAndSort(tied, moveDown).map((x) => x.id),
    ['b', 'a', 'c'],
  )
})

// --- PaymentBillsPage.tsx tests (P2 #15) ---

test('PaymentBillsPage: resolveBuyerPhoneOnPartnerChange never leaks Partner A phone onto Partner B', () => {
  const { exports: pb } = loadTsModule('./PaymentBillsPage.tsx', {
    './lib/accountingSearch': accountingDateUtils,
    './api': apiMock,
  })

  // Selecting Partner A fills phone
  const step1 = pb.resolveBuyerPhoneOnPartnerChange({
    currentPhone: '',
    autoFilledPhone: null,
    previousPartnerId: null,
    nextPartnerId: 'A',
    nextPartnerPhone: '+380501111111',
  })
  assert.deepEqual(step1, { buyerPhone: '+380501111111', autoFilledPhone: '+380501111111' })

  // Switching to Partner B replaces Partner A phone with Partner B phone
  const step2 = pb.resolveBuyerPhoneOnPartnerChange({
    currentPhone: step1.buyerPhone,
    autoFilledPhone: step1.autoFilledPhone,
    previousPartnerId: 'A',
    nextPartnerId: 'B',
    nextPartnerPhone: '+380672222222',
  })
  assert.deepEqual(step2, { buyerPhone: '+380672222222', autoFilledPhone: '+380672222222' })

  // Switching to Partner C with no phone clears Partner B phone
  const step3 = pb.resolveBuyerPhoneOnPartnerChange({
    currentPhone: step2.buyerPhone,
    autoFilledPhone: step2.autoFilledPhone,
    previousPartnerId: 'B',
    nextPartnerId: 'C',
    nextPartnerPhone: null,
  })
  assert.deepEqual(step3, { buyerPhone: '', autoFilledPhone: null })

  // Clearing partner clears auto-filled phone, but preserves manually entered phone
  assert.deepEqual(
    pb.resolveBuyerPhoneOnPartnerChange({
      currentPhone: '+380501111111',
      autoFilledPhone: '+380501111111',
      previousPartnerId: 'A',
      nextPartnerId: null,
      nextPartnerPhone: null,
    }),
    { buyerPhone: '', autoFilledPhone: null },
  )
  assert.deepEqual(
    pb.resolveBuyerPhoneOnPartnerChange({
      currentPhone: '+380999999999',
      autoFilledPhone: null,
      previousPartnerId: 'A',
      nextPartnerId: null,
      nextPartnerPhone: null,
    }),
    { buyerPhone: '+380999999999', autoFilledPhone: null },
  )
})

// --- MoneyAccounts.tsx tests (P2 #19) ---

test('MoneyAccounts: computeMoneyAccountTotals keeps KPIs consistent with displayed accounts when archived are hidden', () => {
  const { exports: ma } = loadTsModule('./MoneyAccounts.tsx', {
    './lib/accountingSearch': accountingDateUtils,
    './api': apiMock,
  })

  const accounts = [
    { kind: 'cash', balance: '1000.10', inTransit: '0.00', isArchived: false },
    { kind: 'bank', balance: '2500.20', inTransit: '0.00', isArchived: false },
    { kind: 'bank', balance: '900.00', inTransit: '150.00', isArchived: true },
    { kind: 'cash', balance: '0.00', inTransit: '0.00', isArchived: true },
  ]

  const activeOnly = ma.computeMoneyAccountTotals(accounts, false)
  assert.deepEqual(activeOnly, {
    cashTotal: '1000.10',
    bankTotal: '2500.20',
    inTransit: '0.00',
    hasInTransit: false,
    showInTransitCol: false,
    grandTotal: '3500.30',
    hiddenArchivedCount: 1,
    hiddenArchivedBalance: '1050.00',
  })

  const withArchived = ma.computeMoneyAccountTotals(accounts, true)
  assert.deepEqual(withArchived, {
    cashTotal: '1000.10',
    bankTotal: '3400.20',
    inTransit: '150.00',
    hasInTransit: true,
    showInTransitCol: true,
    grandTotal: '4550.30',
    hiddenArchivedCount: 0,
    hiddenArchivedBalance: '0.00',
  })
})

// --- Bundle / optimization regression guards ---

test('Bundle hygiene: accounting pages dynamically import printDocuments (no static qrcode bloat)', () => {
  const files = ['./AccountingPage.tsx', './PaymentBillsPage.tsx', './PartnerDocuments.tsx']
  const staticRuntimePrintImport = /^import\s+(?!type\b).*from\s+['"]\.\/printDocuments['"]/m
  for (const rel of files) {
    const src = readFileSync(new URL(rel, import.meta.url), 'utf8')
    assert.equal(staticRuntimePrintImport.test(src), false, `${rel} must not statically import ./printDocuments`)
    assert.match(src, /import\(['"]\.\/printDocuments['"]\)/, `${rel} should dynamically import ./printDocuments`)
  }
})

test('Optimization guards: Partners lazy-loads heavy tabs/modals with 200-row directory pages and ExpensesPage gates reportQuery by mode', () => {
  const partnersSrc = readFileSync(new URL('./Partners.tsx', import.meta.url), 'utf8')
  assert.match(partnersSrc, /DIRECTORY_PAGE_SIZE\s*=\s*200/)
  assert.match(partnersSrc, /lazy\(\(\)\s*=>\s*import\(['"]\.\/PartnerDocuments['"]\)/)
  assert.match(partnersSrc, /lazy\(\(\)\s*=>\s*import\(['"]\.\/SupplierOffersPanel['"]\)/)
  assert.match(partnersSrc, /lazy\(\(\)\s*=>\s*import\(['"]\.\/EditRegister['"]\)/)

  const expensesSrc = readFileSync(new URL('./ExpensesPage.tsx', import.meta.url), 'utf8')
  assert.match(expensesSrc, /'expenses\/report\?' \+ reportFilter,\s*mode === 'report'/)
})
