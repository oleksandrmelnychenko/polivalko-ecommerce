import assert from 'node:assert/strict'
import test from 'node:test'
import { computePriceDelta, formatPriceInput, incrementLineQuantity } from './scannerMath.ts'

test('incrementLineQuantity handles integers, decimals, empty strings, and caps cleanly', () => {
  assert.equal(incrementLineQuantity(''), '1')
  assert.equal(incrementLineQuantity('0'), '1')
  assert.equal(incrementLineQuantity('1'), '2')
  assert.equal(incrementLineQuantity('1.5'), '2.5')
  assert.equal(incrementLineQuantity('0,2'), '1.2')
  assert.equal(incrementLineQuantity('not-a-number'), '1')
  assert.equal(incrementLineQuantity('1000000'), '1000000')
})

test('formatPriceInput returns empty for null, zero, negative, or non-finite values', () => {
  assert.equal(formatPriceInput(null), '')
  assert.equal(formatPriceInput(undefined), '')
  assert.equal(formatPriceInput(0), '')
  assert.equal(formatPriceInput(-5), '')
  assert.equal(formatPriceInput(Number.NaN), '')
  assert.equal(formatPriceInput(72.5), '72.5')
  assert.equal(formatPriceInput(100), '100')
})

test('computePriceDelta safely ignores null, zero, or <=1% changes', () => {
  assert.equal(computePriceDelta('100', null, 150), null)
  assert.equal(computePriceDelta('100', 0, 150), null)
  assert.equal(computePriceDelta('', 100, 150), null)
  assert.equal(computePriceDelta('0', 100, 150), null)
  assert.equal(computePriceDelta('101', 100, 150), null)
  assert.equal(computePriceDelta('99', 100, 150), null)
})

test('computePriceDelta formats warm increase and green decrease badges with margin tooltip', () => {
  const up = computePriceDelta('112', 100, 160)
  assert.ok(up)
  assert.equal(up.tone, 'increase')
  assert.equal(up.label, '+12%')
  assert.match(up.tooltip, /100,00 грн/)
  assert.match(up.tooltip, /160,00 грн/)
  assert.match(up.tooltip, /30\.0%/)

  const down = computePriceDelta('95', 100, null)
  assert.ok(down)
  assert.equal(down.tone, 'decrease')
  assert.equal(down.label, '−5%')
  assert.match(down.tooltip, /100,00 грн/)
  assert.doesNotMatch(down.tooltip, /Роздріб/)
})
