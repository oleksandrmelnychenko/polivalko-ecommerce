import assert from 'node:assert/strict'
import test from 'node:test'
import { conflictsWithShopReservation } from './stockImpact.ts'

test('a physical shortage does not imply a shop reservation', () => {
  for (const reservedQuantity of [0, null, undefined]) {
    assert.equal(conflictsWithShopReservation({ after: -4, reservedQuantity }), false)
  }
})

test('a positive reservation is protected up to its exact quantity', () => {
  for (const after of [-1, 0, 1.249]) {
    assert.equal(conflictsWithShopReservation({ after, reservedQuantity: 1.25 }), true)
  }
  for (const after of [1.25, 1.251]) {
    assert.equal(conflictsWithShopReservation({ after, reservedQuantity: 1.25 }), false)
  }
})
