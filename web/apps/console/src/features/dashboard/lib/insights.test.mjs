import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import ts from 'typescript'

const require = createRequire(import.meta.url)

function loadTsModule(url, deps = {}) {
  const source = readFileSync(url, 'utf8')
  const { outputText } = ts.transpileModule(source, {
    compilerOptions: { module: ts.ModuleKind.CommonJS, jsx: ts.JsxEmit.ReactJSX, target: ts.ScriptTarget.ES2022 },
  })
  const mod = {}
  runInThisContext(`(exports,require) => { ${outputText}\n }`)(mod, (name) => deps[name] ?? require(name))
  return mod
}

const insights = loadTsModule(new URL('./insights.ts', import.meta.url))

function dayList(startIso, count, amountFn = () => 100) {
  return Array.from({ length: count }, (_, i) => {
    const date = insights.addDaysIso(startIso, i)
    return { date, count: 1, amount: amountFn(date, i) }
  })
}

test('alignCompareDays aligns leap-year YoY by calendar month-day without shifting March..December', () => {
  // 2025 (365 days) vs 2024 (366 days, leap year with 2024-02-29)
  const days = dayList('2025-02-27', 4, (_, i) => (i + 1) * 100) // Feb 27, 28, Mar 1, Mar 2
  const compare = dayList('2024-02-27', 5, (_, i) => (i + 1) * 10) // Feb 27, 28, 29, Mar 1, Mar 2
  const { aligned, tableRows } = insights.alignCompareDays(days, compare, 'yoy')

  assert.deepEqual(
    aligned.map((c) => c?.date ?? null),
    ['2024-02-27', '2024-02-28', '2024-03-01', '2024-03-02'],
  )
  // 2024-02-29 is preserved in chronological position between Feb 28 and Mar 1 in tableRows
  assert.deepEqual(
    tableRows.map((r) => [r.day?.date ?? null, r.compare?.date ?? null]),
    [
      ['2025-02-27', '2024-02-27'],
      ['2025-02-28', '2024-02-28'],
      [null, '2024-02-29'],
      ['2025-03-01', '2024-03-01'],
      ['2025-03-02', '2024-03-02'],
    ],
  )
})

test('alignCompareDays handles leap year current (2024) vs non-leap YoY (2023) without stealing Feb 28', () => {
  const days = dayList('2024-02-28', 3) // Feb 28, Feb 29, Mar 1
  const compare = dayList('2023-02-28', 2) // Feb 28, Mar 1
  const { aligned } = insights.alignCompareDays(days, compare, 'yoy')
  assert.deepEqual(
    aligned.map((c) => c?.date ?? null),
    ['2023-02-28', null, '2023-03-01'],
  )

  // Single-day Feb 29 YoY falls back to Feb 28 when Feb 28 is not in current days
  const single = insights.alignCompareDays(dayList('2024-02-29', 1), dayList('2023-02-28', 1), 'yoy')
  assert.deepEqual(
    single.aligned.map((c) => c?.date ?? null),
    ['2023-02-28'],
  )
})

test('alignCompareDays preserves extra custom comparison days in tableRows', () => {
  const days = dayList('2026-12-01', 2)
  const compare = dayList('2026-11-01', 5)
  const { aligned, tableRows } = insights.alignCompareDays(days, compare, 'custom')
  assert.equal(aligned.length, 2)
  assert.equal(tableRows.length, 5)
  assert.deepEqual(
    tableRows.map((r) => [r.day?.date ?? null, r.compare?.date ?? null]),
    [
      ['2026-12-01', '2026-11-01'],
      ['2026-12-02', '2026-11-02'],
      [null, '2026-11-03'],
      [null, '2026-11-04'],
      [null, '2026-11-05'],
    ],
  )
})

test('readDashboardPeriod falls back safely when compareFrom > compareTo or compareTo is missing', () => {
  const params = new URLSearchParams('from=2026-11-01&to=2026-11-30&compare=custom&compareFrom=2026-10-15')
  const state = insights.readDashboardPeriod(params)
  assert.equal(state.compareFrom, '2025-11-01')
  assert.equal(state.compareTo, '2025-11-30')
  assert.ok(state.compareFrom <= state.compareTo)
})

test('trailingEmptyDays counts missing days after latest doc inside period', () => {
  assert.equal(insights.trailingEmptyDays('2026-11-10', '2026-12-09', '2026-12-06'), 3)
  assert.equal(insights.trailingEmptyDays('2026-11-10', '2026-12-09', '2026-12-09'), 0)
  assert.equal(insights.trailingEmptyDays('2026-11-10', '2026-12-09', '2026-11-05'), 0)
  assert.equal(insights.trailingEmptyDays('2026-11-10', '2026-12-09', null), 0)
})

test('RevenueChart legend shows full compareTotal even when compareDays is longer than days', () => {
  const revenueChart = loadTsModule(new URL('../components/RevenueChart.tsx', import.meta.url), {
    '@polivalko/shared/lib/format': {
      formatPrice: (n) => `${n} UAH`,
      plural: (n, a, b, c) => (n === 1 ? a : b || c),
    },
    '@/shared/ui/data-table/useElementClientWidth': { useElementClientWidth: () => 600 },
    '../lib/insights': insights,
  })
  const days = dayList('2026-12-01', 2, () => 100) // total 200
  const compareDays = dayList('2026-11-01', 5, () => 50) // total 250 (first 2 would only be 100!)
  const html = renderToStaticMarkup(
    createElement(revenueChart.RevenueChart, {
      days,
      compareDays,
      compareMode: 'custom',
      metric: 'revenue',
      documents: true,
    }),
  )
  assert.match(html, /200 UAH/)
  assert.match(html, /250 UAH/)
  assert.match(html, /\(5 дн\. проти 2 дн\.\)/)
  assert.match(html, /Таблиця за днями \(5\)/)
})

test('RevenueChart only labels the final web bar as "сьогодні" when its date is Kyiv today', () => {
  const revenueChart = loadTsModule(new URL('../components/RevenueChart.tsx', import.meta.url), {
    '@polivalko/shared/lib/format': {
      formatPrice: (n) => `${n} UAH`,
      plural: (n, a, b, c) => (n === 1 ? a : b || c),
    },
    '@/shared/ui/data-table/useElementClientWidth': { useElementClientWidth: () => 600 },
    '../lib/insights': insights,
  })
  const pastHtml = renderToStaticMarkup(
    createElement(revenueChart.RevenueChart, {
      days: dayList('2025-01-01', 5, () => 100),
      metric: 'revenue',
      documents: false,
    }),
  )
  assert.doesNotMatch(pastHtml, /сьогодні/)

  const todayIso = insights.kyivTodayIso()
  const currentHtml = renderToStaticMarkup(
    createElement(revenueChart.RevenueChart, {
      days: dayList(insights.addDaysIso(todayIso, -4), 5, () => 100),
      metric: 'revenue',
      documents: false,
    }),
  )
  assert.match(currentHtml, /сьогодні/)
})

test('supplierBasketAccountKey returns the same key for Dashboard and Suppliers pages when userName !== email', () => {
  assert.equal(
    insights.supplierBasketAccountKey({ id: 'u1', userName: 'manager2', email: 'manager2@example.com' }),
    'manager2',
  )
  assert.equal(insights.supplierBasketAccountKey({ id: 'u2', userName: '', email: 'a@b.com' }), 'a@b.com')
  assert.equal(insights.supplierBasketAccountKey({ id: 'u3', userName: '', email: '' }), 'u3')
  assert.equal(insights.supplierBasketAccountKey(null), '')
})

test('alignPeriodToLatest trims custom compare bounds for anchored periods and shifts them for rolling presets', () => {
  const anchored = insights.alignPeriodToLatest(
    {
      preset: 'custom',
      days: 30,
      from: '2026-12-01',
      to: '2026-12-09',
      isCustomRange: true,
      compare: 'custom',
      compareFrom: '2025-12-01',
      compareTo: '2025-12-09',
    },
    '2026-12-09',
    '2026-12-06',
  )
  assert.deepEqual(anchored, {
    from: '2026-12-01',
    to: '2026-12-06',
    compareFrom: '2025-12-01',
    compareTo: '2025-12-06',
  })

  // Does not expand a custom compare range that is already shorter than the aligned period
  const shorter = insights.alignPeriodToLatest(
    {
      preset: 'month',
      days: 30,
      from: '2026-12-01',
      to: '2026-12-09',
      isCustomRange: true,
      compare: 'custom',
      compareFrom: '2025-12-01',
      compareTo: '2025-12-04',
    },
    '2026-12-09',
    '2026-12-06',
  )
  assert.deepEqual(shorter, {
    from: '2026-12-01',
    to: '2026-12-06',
    compareFrom: '2025-12-01',
    compareTo: '2025-12-04',
  })

  // Rolling preset shifts both current and custom compare windows back by trailing empty days
  const rolling = insights.alignPeriodToLatest(
    {
      preset: '7',
      days: 7,
      from: '2026-12-03',
      to: '2026-12-09',
      isCustomRange: false,
      compare: 'custom',
      compareFrom: '2025-12-03',
      compareTo: '2025-12-09',
    },
    '2026-12-09',
    '2026-12-06',
  )
  assert.deepEqual(rolling, {
    from: '2026-11-30',
    to: '2026-12-06',
    compareFrom: '2025-11-30',
    compareTo: '2025-12-06',
  })
})

test('formatUnitLabel matches КСПОВО / backend register unit codes', () => {
  const salesFormat = loadTsModule(new URL('../../../shared/lib/salesFormat.ts', import.meta.url), {
    '@polivalko/shared/lib/format': { formatPrice: (n) => `${n} ₴` },
  })
  assert.equal(salesFormat.formatUnitLabel('0168'), 'мл')
  assert.equal(salesFormat.formatUnitLabel('168'), 'мл')
  assert.equal(salesFormat.formatUnitLabel('0166'), 'л')
  assert.equal(salesFormat.formatUnitLabel('166'), 'л')
  assert.equal(salesFormat.formatUnitLabel('0306'), 'т')
  assert.equal(salesFormat.formatUnitLabel('306'), 'т')
  assert.equal(salesFormat.formatUnitLabel('0008'), 'км')
  assert.equal(salesFormat.formatUnitLabel('008'), 'км')
  assert.equal(salesFormat.formatUnitLabel('0301'), 'кг')
  assert.equal(salesFormat.formatUnitLabel('301'), 'кг')
  assert.equal(salesFormat.formatUnitLabel('0009'), '0009')
})

test('problemText prefers validation errors over generic ASP.NET ValidationProblem title', () => {
  const problem = loadTsModule(new URL('../../../../../../packages/shared/api/problem.ts', import.meta.url))
  assert.equal(
    problem.problemText(
      {
        title: 'One or more validation errors occurred.',
        errors: { to: ['Період не може перевищувати 366 днів.'] },
      },
      'Помилка',
    ),
    'Період не може перевищувати 366 днів.',
  )
  assert.equal(problem.problemText({ title: 'Помилка', detail: 'Деталі' }, 'Fallback'), 'Помилка. Деталі')
  assert.equal(problem.problemText({ title: 'Лише заголовок' }, 'Fallback'), 'Лише заголовок')
  assert.equal(problem.problemText(undefined, 'Fallback'), 'Fallback')
})
