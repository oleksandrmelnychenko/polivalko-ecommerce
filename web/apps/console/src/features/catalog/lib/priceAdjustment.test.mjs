import assert from 'node:assert/strict'
import test from 'node:test'
import {
  computeAdjustedPrice,
  computeFormulaPrice,
  computeMarginMetrics,
  conflictReasonLabel,
  diffPercent,
  evaluatePriceRisks,
  extractPriceConflicts,
  isBulkValueValid,
  parsePriceInput,
  resolveEffectiveOldPrice,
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

test('computeFormulaPrice supports markup_cost and margin_cost with guards', () => {
  assert.equal(computeFormulaPrice(0, 100, 'markup_cost', 40, 'int'), 140)
  assert.equal(computeFormulaPrice(0, 54.95, 'markup_cost', 80, '9'), 99)
  assert.equal(computeFormulaPrice(0, null, 'markup_cost', 40, 'int'), null)
  assert.equal(computeFormulaPrice(0, 70, 'margin_cost', 30, 'int'), 100)
  assert.equal(computeFormulaPrice(0, 70, 'margin_cost', 99, 'int'), null)
  assert.equal(computeFormulaPrice(0, 70, 'margin_cost', -5, 'int'), null)
})

test('computeMarginMetrics computes profit, markup, gross margin, and below-cost flag', () => {
  const healthy = computeMarginMetrics(150, 100)
  assert.ok(healthy)
  assert.equal(healthy.profit, 50)
  assert.equal(healthy.markupPct, 50)
  assert.equal(Math.round((healthy.marginPct ?? 0) * 10) / 10, 33.3)
  assert.equal(healthy.isBelowCost, false)

  const loss = computeMarginMetrics(85, 100)
  assert.ok(loss)
  assert.equal(loss.profit, -15)
  assert.equal(loss.isBelowCost, true)

  assert.equal(computeMarginMetrics(150, null), null)
  assert.equal(computeMarginMetrics(150, 0), null)
})

test('diffPercent returns null for zero current price', () => {
  assert.equal(diffPercent(0, 100), null)
  assert.equal(diffPercent(200, 250), 25)
})

test('evaluatePriceRisks catches zeroing, below-cost, large drops, large jumps, and invalid compare-at', () => {
  assert.deepEqual(evaluatePriceRisks(200, 220, null, 140), [])
  assert.equal(evaluatePriceRisks(200, 0, null, 140)[0].kind, 'zero_price')
  assert.equal(evaluatePriceRisks(200, 130, null, 140)[0].kind, 'below_cost')
  assert.equal(evaluatePriceRisks(200, 90, null)[0].kind, 'large_drop')
  assert.equal(evaluatePriceRisks(200, 450, null)[0].kind, 'large_jump')
  assert.equal(evaluatePriceRisks(200, 220, 200)[0].kind, 'compare_not_higher')
})

test('extractPriceConflicts maps backend 409 conflict payload to per-product labels', () => {
  const conflicts = extractPriceConflicts({
    conflicts: [
      { productId: 'p1', reason: 'price_changed' },
      { productId: 'p2', reason: 'archived' },
    ],
  })
  assert.equal(conflicts.p1, conflictReasonLabel('price_changed'))
  assert.equal(conflicts.p2, conflictReasonLabel('archived'))
})

test('isBulkValueValid rejects percent below -100 and invalid margin/fixed values', () => {
  assert.equal(isBulkValueValid('percent', -100), true)
  assert.equal(isBulkValueValid('percent', -101), false)
  assert.equal(isBulkValueValid('percent', 15), true)
  assert.equal(isBulkValueValid('fixed', 0), true)
  assert.equal(isBulkValueValid('fixed', -1), false)
  assert.equal(isBulkValueValid('margin_cost', 98.9), true)
  assert.equal(isBulkValueValid('margin_cost', 99), false)
  assert.equal(isBulkValueValid('delta', -500), true)
  assert.equal(isBulkValueValid('percent', null), false)
})

test('resolveEffectiveOldPrice auto-clears stale compare-at price when raising price above old price', () => {
  assert.deepEqual(resolveEffectiveOldPrice(200, 250, 260, 'unchanged', null), {
    oldPrice: null,
    autoCleared: true,
  })
  assert.deepEqual(resolveEffectiveOldPrice(200, 250, 220, 'unchanged', null), {
    oldPrice: 250,
    autoCleared: false,
  })
  assert.deepEqual(resolveEffectiveOldPrice(200, 250, 260, 'set', 240), {
    oldPrice: 240,
    autoCleared: false,
  })
  assert.deepEqual(resolveEffectiveOldPrice(200, 250, 180, 'clear', null), {
    oldPrice: null,
    autoCleared: false,
  })
})
