import assert from 'node:assert/strict'
import test from 'node:test'
import { rememberOriginals, restoreImportRow } from './importCorrections.ts'

const dateError = {
  line: 2, code: '00011642', name: 'Тест', action: 'error',
  values: { code: '00011642', price: '', sku: '00012345' },
  problems: { price: 'Клітинка F2. Замість значення вказано дату або час.' },
  details: ['Клітинка F2. Замість значення вказано дату або час.'],
}
const stockError = { line: 9, action: 'error', values: { stock: '-3' }, details: ['Перевірте залишок.'] }
const skip = { skip: true, values: {} }

test('restore after multiple reviews immediately returns original fields and errors, even in a reordered list', () => {
  const edits = { 2: { skip: false, values: { price: '-1' } }, 9: skip }
  const first = rememberOriginals([dateError, stockError], edits, {})
  const invalid = { line: 2, action: 'error', values: { price: '-1' }, details: ['Перевірте ціну.'] }
  const draft = { ...edits, 2: { skip: false, values: { price: '42,25', code: '0002' } } }
  const originals = rememberOriginals([invalid, stockError], draft, first)
  const corrected = { line: 2, code: '0002', action: 'create', values: { price: '42.25', code: '0002' } }
  const skipped = { ...stockError, action: 'skipped' }
  const rows = [skipped, corrected]
  const next = restoreImportRow(rows, 1, originals, draft)
  assert.equal(next.rows[1], dateError)
  assert.equal(next.rows[0], skipped)
  assert.deepEqual(next.draft, { 9: skip })
  assert.equal(rows[1], corrected)
  assert.equal(draft[2].values.price, '42,25')
  assert.deepEqual(rememberOriginals(rows, next.draft, originals), { 9: stockError })
})

test('restore a skipped row with edits and keep the other pending changes', () => {
  const edits = { 9: { skip: true, values: { stock: '4' } } }
  const originals = rememberOriginals([dateError, stockError], edits, {})
  const rows = [dateError, { line: 9, action: 'skipped', values: { stock: '4' } }]
  const pending = { skip: false, values: { price: '0' } }
  const next = restoreImportRow(rows, 1, originals, { ...edits, 2: pending })
  assert.equal(next.rows[1], stockError)
  assert.deepEqual(next.draft, { 2: pending })
})

test('reset before first recheck uses the current file and does not keep any edits', () => {
  const rows = [dateError]
  const next = restoreImportRow(rows, 0, {}, { 2: { skip: false, values: { price: '42' } } })
  assert.equal(next.rows[0], dateError)
  assert.deepEqual(next.draft, {})
})
