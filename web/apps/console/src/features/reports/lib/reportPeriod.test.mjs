import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import ts from 'typescript'

function transpile(relativeUrl) {
  const source = readFileSync(new URL(relativeUrl, import.meta.url), 'utf8')
  return ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText
}

const kyivExports = {}
runInThisContext(`(exports) => { ${transpile('../../../shared/lib/kyivTime.ts')}\n }`)(kyivExports)

const formatExports = {
  formatPrice(value) {
    const n = Number(value)
    const fmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: Number.isInteger(n) ? 0 : 2, maximumFractionDigits: 2 })
    return `${fmt.format(n)}\u00a0₴`
  },
}

const mod = {}
const fakeRequire = (id) => {
  if (id === '@/shared/lib/kyivTime') return kyivExports
  if (id === '@polivalko/shared/lib/format') return formatExports
  throw new Error(`Unexpected require: ${id}`)
}
runInThisContext(`(exports, require) => { ${transpile('./reportPeriod.ts')}\n }`)(mod, fakeRequire)

const {
  parseReportParams,
  buildReportSearchParams,
  stepReportDay,
  pickSingleDay,
  resolveOptimisticPeriod,
  resolveCustomRangeDefault,
  comparisonLabel,
  comparisonShortLabel,
  computeDelta,
  formatSignedMoney,
  formatSignedCount,
  isSingleDayState,
  resolveActiveDay,
} = mod

test('parseReportParams defaults to today + previous_period + all', () => {
  const state = parseReportParams(new URLSearchParams(), '2026-12-06')
  assert.deepEqual(state, { preset: 'today', compare: 'previous_period', channel: 'all' })
  assert.equal(isSingleDayState(state), true)
  assert.equal(resolveActiveDay(state, '2026-12-06'), '2026-12-06')
})

test('parseReportParams infers day preset when only date is provided and clamps future dates', () => {
  const past = parseReportParams(new URLSearchParams('date=2026-12-01&compare=previous_week&channel=pos'), '2026-12-06')
  assert.deepEqual(past, { preset: 'day', date: '2026-12-01', compare: 'previous_week', channel: 'pos' })

  const future = parseReportParams(new URLSearchParams('preset=day&date=2027-01-10'), '2026-12-06')
  assert.equal(future.date, '2026-12-06')
})

test('parseReportParams normalizes reversed custom range and rejects invalid values', () => {
  const reversed = parseReportParams(new URLSearchParams('preset=custom&from=2026-12-05&to=2026-12-01'), '2026-12-06')
  assert.equal(reversed.from, '2026-12-01')
  assert.equal(reversed.to, '2026-12-05')

  const invalid = parseReportParams(new URLSearchParams('preset=bogus&compare=nope&channel=weird'), '2026-12-06')
  assert.deepEqual(invalid, { preset: 'today', compare: 'previous_period', channel: 'all' })
})

test('buildReportSearchParams omits default values to keep URLs clean', () => {
  assert.equal(
    buildReportSearchParams({ preset: 'today', compare: 'previous_period', channel: 'all' }).toString(),
    '',
  )
  assert.equal(
    buildReportSearchParams({ preset: 'day', date: '2026-12-02', compare: 'previous_week', channel: 'online' }).toString(),
    'preset=day&date=2026-12-02&compare=previous_week&channel=online',
  )
  assert.equal(
    buildReportSearchParams({ preset: 'custom', from: '2026-11-25', to: '2026-12-01', compare: 'none', channel: 'all' }).toString(),
    'preset=custom&from=2026-11-25&to=2026-12-01&compare=none',
  )
})

test('stepReportDay and pickSingleDay snap to today/yesterday and clamp at today', () => {
  assert.deepEqual(stepReportDay('2026-12-06', -1, '2026-12-06'), { preset: 'yesterday', date: undefined })
  assert.deepEqual(stepReportDay('2026-12-05', -1, '2026-12-06'), { preset: 'day', date: '2026-12-04' })
  assert.deepEqual(stepReportDay('2026-12-05', 1, '2026-12-06'), { preset: 'today', date: undefined })
  assert.deepEqual(stepReportDay('2026-12-06', 1, '2026-12-06'), { preset: 'today', date: undefined })
  assert.deepEqual(pickSingleDay('2026-12-05', '2026-12-06'), { preset: 'yesterday', date: undefined })
  assert.deepEqual(pickSingleDay('2026-12-03', '2026-12-06'), { preset: 'day', date: '2026-12-03' })
})

test('comparison labels and delta formatting handle positive, negative, inverse, and zero-base cases', () => {
  assert.equal(comparisonLabel('previous_week'), 'Тиждень тому')
  assert.equal(comparisonShortLabel('previous_period', true), 'Попередній день')
  assert.equal(comparisonShortLabel('previous_period', false), 'Попередній період')

  const up = computeDelta(1200, 1000)
  assert.equal(up.kind, 'up')
  assert.equal(up.good, true)
  assert.equal(up.percentLabel, '+20%')
  assert.equal(up.diff, 200)

  const refundsUp = computeDelta(500, 200, true)
  assert.equal(refundsUp.kind, 'up')
  assert.equal(refundsUp.good, false)

  const refundsDown = computeDelta(100, 200, true)
  assert.equal(refundsDown.kind, 'down')
  assert.equal(refundsDown.good, true)
  assert.equal(refundsDown.percentLabel, '−50%')

  const fromZero = computeDelta(350, 0)
  assert.equal(fromZero.kind, 'up')
  assert.equal(fromZero.percentLabel, 'з нуля')

  const bothZero = computeDelta(0, 0)
  assert.equal(bothZero.kind, 'flat')
  assert.equal(bothZero.percentLabel, '0%')

  assert.equal(computeDelta(100, null), null)
  assert.equal(formatSignedCount(15), '+15')
  assert.equal(formatSignedCount(-4), '−4')
  assert.equal(formatSignedCount(0), '0')
  assert.match(formatSignedMoney(3450), /^\+3.*450.*₴$/)
  assert.match(formatSignedMoney(-120.5), /^−120,50.*₴$/)
})

test('resolveOptimisticPeriod matches backend ReportPeriod.Resolve across all presets and comparisons', () => {
  // 2026-12-08 is Tuesday
  const today = '2026-12-08'
  const base = { compare: 'previous_period', channel: 'all' }

  assert.deepEqual(resolveOptimisticPeriod({ ...base, preset: 'today' }, today), {
    from: '2026-12-08',
    to: '2026-12-08',
    compareFrom: '2026-12-07',
    compareTo: '2026-12-07',
  })

  assert.deepEqual(resolveOptimisticPeriod({ ...base, preset: 'yesterday' }, today), {
    from: '2026-12-07',
    to: '2026-12-07',
    compareFrom: '2026-12-06',
    compareTo: '2026-12-06',
  })

  assert.deepEqual(resolveOptimisticPeriod({ ...base, preset: 'week' }, today), {
    from: '2026-12-07',
    to: '2026-12-08',
    compareFrom: '2026-12-05',
    compareTo: '2026-12-06',
  })

  assert.deepEqual(resolveOptimisticPeriod({ ...base, preset: 'last_week' }, today), {
    from: '2026-11-30',
    to: '2026-12-06',
    compareFrom: '2026-11-23',
    compareTo: '2026-11-29',
  })

  assert.deepEqual(resolveOptimisticPeriod({ ...base, preset: 'last_7d' }, today), {
    from: '2026-12-02',
    to: '2026-12-08',
    compareFrom: '2026-11-25',
    compareTo: '2026-12-01',
  })

  assert.deepEqual(resolveOptimisticPeriod({ ...base, preset: 'last_30d' }, today), {
    from: '2026-11-09',
    to: '2026-12-08',
    compareFrom: '2026-10-10',
    compareTo: '2026-11-08',
  })

  assert.deepEqual(resolveOptimisticPeriod({ ...base, preset: 'day', date: '2026-12-03' }, today), {
    from: '2026-12-03',
    to: '2026-12-03',
    compareFrom: '2026-12-02',
    compareTo: '2026-12-02',
  })

  assert.deepEqual(
    resolveOptimisticPeriod({ preset: 'custom', from: '2026-12-01', to: '2026-12-05', compare: 'previous_week', channel: 'all' }, today),
    {
      from: '2026-12-01',
      to: '2026-12-05',
      compareFrom: '2026-11-24',
      compareTo: '2026-11-28',
    },
  )

  // Leap year previous_year clamp: 2024-02-29 -> 2023-02-28
  assert.deepEqual(
    resolveOptimisticPeriod({ preset: 'day', date: '2024-02-29', compare: 'previous_year', channel: 'all' }, '2024-03-01'),
    {
      from: '2024-02-29',
      to: '2024-02-29',
      compareFrom: '2023-02-28',
      compareTo: '2023-02-28',
    },
  )

  assert.deepEqual(
    resolveOptimisticPeriod({ preset: 'today', compare: 'none', channel: 'all' }, today),
    {
      from: '2026-12-08',
      to: '2026-12-08',
      compareFrom: null,
      compareTo: null,
    },
  )
})

test('resolveCustomRangeDefault initializes a 7-day range from single-day presets and preserves multi-day ranges', () => {
  const today = '2026-12-08'

  assert.deepEqual(
    resolveCustomRangeDefault({ preset: 'today', compare: 'previous_period', channel: 'all' }, { from: today, to: today }, today),
    { from: '2026-12-02', to: '2026-12-08' },
  )

  assert.deepEqual(
    resolveCustomRangeDefault({ preset: 'yesterday', compare: 'previous_period', channel: 'all' }, { from: '2026-12-07', to: '2026-12-07' }, today),
    { from: '2026-12-02', to: '2026-12-08' },
  )

  assert.deepEqual(
    resolveCustomRangeDefault({ preset: 'day', date: '2026-12-03', compare: 'previous_period', channel: 'all' }, { from: '2026-12-03', to: '2026-12-03' }, today),
    { from: '2026-12-02', to: '2026-12-08' },
  )

  assert.deepEqual(
    resolveCustomRangeDefault({ preset: 'last_30d', compare: 'previous_period', channel: 'all' }, { from: '2026-11-09', to: '2026-12-08' }, today),
    { from: '2026-11-09', to: '2026-12-08' },
  )
})

test('supplier survives a day change and custom comparison dates', () => {
  const supplier = 'valko-dntrade:partner-1'
  for (const url of ['preset=day&date=2026-09-01', 'preset=custom&from=2025-01-01&to=2025-03-31', 'preset=last_30d']) {
    const params = new URLSearchParams(url)
    params.set('supplier', supplier)
    const state = parseReportParams(params, '2026-11-25')
    assert.equal(state.supplier, supplier)
    assert.equal(buildReportSearchParams(state).get('supplier'), supplier)
    assert.equal(buildReportSearchParams({ ...state, supplier: undefined }).has('supplier'), false)
  }
})
