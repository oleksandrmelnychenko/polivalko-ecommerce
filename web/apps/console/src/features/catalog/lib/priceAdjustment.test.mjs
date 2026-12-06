import assert from 'node:assert/strict'
import test from 'node:test'
import {
  computeAdjustedPrice,
  diffPercent,
  parsePriceInput,
  roundAdjustedPrice,
} from './priceAdjustment.ts'

test('parsePriceInput accepts integers, commas, dots and rejects invalid', () => {
  assert.equal(parsePriceInput('120'), 120)
  assert.equal(parsePriceInput(' 120,55 '), 120.55)
  assert.equal(parsePriceInput('0'), 0)
  assert.equal(parsePriceInput('-10'), null)
  assert.equal(parsePriceInput('12.345'), null)
  assert.equal(parsePriceInput('abc'), null)
})

test('roundAdjustedPrice supports int, 5, 10, and ...9 endings', () => {
  assert.equal(roundAdjustedPrice(123.45, 'none'), 123.45)
  assert.equal(roundAdjustedPrice(123.6, 'int'), 124)
  assert.equal(roundAdjustedPrice(123, '5'), 125)
  assert.equal(roundAdjustedPrice(124, '10'), 120)
  assert.equal(roundAdjustedPrice(196, '9'), 199)
  assert.equal(roundAdjustedPrice(254, '9'), 249)
})

test('computeAdjustedPrice applies percent, delta, and fixed modes cleanly', () => {
  assert.equal(computeAdjustedPrice(200, 'percent', 15, 'int'), 230)
  assert.equal(computeAdjustedPrice(200, 'percent', -10, '9'), 179)
  assert.equal(computeAdjustedPrice(200, 'delta', -35, 'none'), 165)
  assert.equal(computeAdjustedPrice(200, 'fixed', 149.5, 'none'), 149.5)
  assert.equal(computeAdjustedPrice(10, 'delta', -50, 'int'), 0)
})

test('diffPercent returns null for zero current price', () => {
  assert.equal(diffPercent(0, 100), null)
  assert.equal(diffPercent(200, 250), 25)
})
