import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import ts from 'typescript'

const source = readFileSync(new URL('./accountingDateUtils.ts', import.meta.url), 'utf8')
const js = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText
const utils = {}
runInThisContext(`(exports) => { ${js}\n }`)(utils)
const { normalizeDateRange, applyDateRangeChange, utcMonthLastDay, utcMonthRange, utcQuarterRange, parseDecimalValue } = utils

test('normalizeDateRange swaps reversed ISO dates and keeps valid ranges untouched', () => {
  assert.deepEqual(normalizeDateRange('2026-05-10', '2026-05-01'), { from: '2026-05-01', to: '2026-05-10' })
  assert.deepEqual(normalizeDateRange('2026-05-01', '2026-05-10'), { from: '2026-05-01', to: '2026-05-10' })
  assert.deepEqual(normalizeDateRange('2026-05-01', ''), { from: '2026-05-01', to: '' })
})

test('applyDateRangeChange preserves from <= to when user moves bounds past each other', () => {
  assert.deepEqual(applyDateRangeChange('2026-04-01', '2026-04-30', 'from', '2026-05-05'), {
    from: '2026-05-05',
    to: '2026-05-05',
  })
  assert.deepEqual(applyDateRangeChange('2026-04-10', '2026-04-30', 'to', '2026-04-01'), {
    from: '2026-04-01',
    to: '2026-04-01',
  })
  assert.deepEqual(applyDateRangeChange('2026-04-10', '2026-04-30', 'from', ''), {
    from: '',
    to: '2026-04-30',
  })
})

test('UTC month and quarter ranges handle leap years and 30/31-day months safely', () => {
  assert.equal(utcMonthLastDay(2024, 1), 29)
  assert.equal(utcMonthLastDay(2026, 1), 28)
  assert.deepEqual(utcMonthRange(2024, 1), { from: '2024-02-01', to: '2024-02-29' })
  assert.deepEqual(utcMonthRange(2026, 3), { from: '2026-04-01', to: '2026-04-30' })
  assert.deepEqual(utcQuarterRange(2026, 2), { from: '2026-01-01', to: '2026-03-31' })
  assert.deepEqual(utcQuarterRange(2026, 5), { from: '2026-04-01', to: '2026-06-30' })
  assert.deepEqual(utcQuarterRange(2026, 11), { from: '2026-10-01', to: '2026-12-31' })
})

test('parseDecimalValue parses Ukrainian commas, spaces, and negatives cleanly', () => {
  assert.equal(parseDecimalValue('1 234,50'), 1234.5)
  assert.equal(parseDecimalValue('-42.25'), -42.25)
  assert.equal(parseDecimalValue(''), null)
  assert.equal(parseDecimalValue(null), null)
})
