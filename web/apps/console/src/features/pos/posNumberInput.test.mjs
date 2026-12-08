import assert from 'node:assert/strict'
import test from 'node:test'
import { parsePosNumberInput, toPosDiscount, toPosMoney } from './posNumberInput.ts'

test('parsePosNumberInput handles numbers, formatted strings, commas, and empty values', () => {
  assert.equal(parsePosNumberInput(500), 500)
  assert.equal(parsePosNumberInput('500'), 500)
  assert.equal(parsePosNumberInput('500.00'), 500)
  assert.equal(parsePosNumberInput('1 250,50 ₴'), 1250.5)
  assert.equal(parsePosNumberInput('10%'), 10)
  assert.equal(parsePosNumberInput(''), '')
  assert.equal(parsePosNumberInput('   '), '')
  assert.equal(parsePosNumberInput(null), '')
  assert.equal(parsePosNumberInput('abc'), null)
  assert.equal(parsePosNumberInput(Number.NaN), null)
})

test('toPosMoney rounds to 2 decimals and clamps negative values to 0', () => {
  assert.equal(toPosMoney('500.00 ₴'), 500)
  assert.equal(toPosMoney('91,75'), 91.75)
  assert.equal(toPosMoney(12.345), 12.35)
  assert.equal(toPosMoney(-50), 0)
  assert.equal(toPosMoney(''), 0)
})

test('toPosDiscount clamps to 0..50 range', () => {
  assert.equal(toPosDiscount('7,5%'), 7.5)
  assert.equal(toPosDiscount(10), 10)
  assert.equal(toPosDiscount(85), 50)
  assert.equal(toPosDiscount(-5), 0)
  assert.equal(toPosDiscount(''), 0)
})
