import assert from 'node:assert/strict'
import test from 'node:test'
import { changedReturnAmount, supplierReturnAmount, supplierSelection } from './supplierReturn.ts'

const line = {
  position: 1, productId: 'a', title: 'Товар', quantity: 1, price: '0.05', total: '0.05', returnedQuantity: 0,
  returnedAmount: '0', remainingQuantity: 1, warehouseQuantity: 1, reservedQuantity: 0,
}

test('repricing two positions by opposite amounts still requires reviewing the draft', () => {
  const source = [ { ...line, total: '27.35', price: '27.35' }, { ...line, position: 2, total: '32.65', price: '32.65' } ]
  const saved = [{ position: 1, quantity: 1, amount: '25.00' }, { position: 2, quantity: 1, amount: '35.00' }]
  assert.deepEqual(changedReturnAmount(source, saved), { position: 1, previous: 2500n, current: 2735n })
  assert.equal(changedReturnAmount(source, saved.map((item, i) => ({ ...item, amount: source[i].total }))), null)
})

test('each part gets the difference of cumulative rounded amounts, including the last cent', () => {
  assert.equal(supplierReturnAmount(line, 0.5), 3n)
  const halfReturned = { ...line, returnedQuantity: 0.5, returnedAmount: '0.03', remainingQuantity: 0.5 }
  assert.equal(supplierReturnAmount(halfReturned, 0.25), 1n)
  assert.equal(supplierReturnAmount(halfReturned, 0.5), 2n)
  assert.equal(supplierReturnAmount({ ...halfReturned, returnedAmount: '0.02' }, 0.5), 3n)
})

test('the final cent of a large receipt survives string serialization and exact addition', () => {
  const huge = { ...line, quantity: 1000000, remainingQuantity: 1000000, price: '99999999.99', total: '99999999990000.00' }
  const odd = { ...huge, returnedQuantity: 0.001, remainingQuantity: 999999.999, returnedAmount: '99999.99' }
  assert.equal(supplierReturnAmount(odd, 999999.999), 9999999989000001n)
  assert.equal(supplierReturnAmount(huge, 0.001), 10000000n)
})

test('multiple original positions sharing one SKU keep their own prices and share physical availability', () => {
  const first = { ...line, price: '12.74', total: '12.74', warehouseQuantity: 1.2, reservedQuantity: 0.2 }
  const second = { ...first, position: 2, price: '8.65', total: '8.65' }
  const exact = supplierSelection([first, second], { 1: '0,6', 2: '0.4' })
  assert.equal(exact.shortage, undefined)
  assert.equal(exact.total, 1110n)
  assert.equal(supplierSelection([first, second], { 1: '0.601', 2: '0.4' }).shortage, first)
})

test('rejects quantities outside the receipt or precision limit and skips unselected positions', () => {
  for (const value of ['1.001', '0.0001', '-1', 'NaN']) {
    assert.equal(supplierSelection([line], { 1: value }).invalid, true)
  }
  assert.deepEqual(supplierSelection([line], { 1: '0.000' }).selected, [])
})
