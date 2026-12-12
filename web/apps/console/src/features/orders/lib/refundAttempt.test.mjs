import assert from 'node:assert/strict'
import test from 'node:test'
import { loadRefundAttempt, refundAttemptExpired, refundAttemptScope, saveRefundAttempt } from './refundAttempt.ts'

const start = Date.UTC(2026, 11, 2)
const lifetime = 72 * 60 * 60 * 1000
const attempt = { key: '44000000-0000-4000-8000-000000000000', createdAt: start, body: {
  lines: [{ productId: '55000000-0000-4000-8000-000000000000', quantity: 2 }], reason: 'Одна позиція',
  returnToStock: false, accountId: '66000000-0000-4000-8000-000000000000',
} }
function tab() {
  const items = new Map()
  return { getItem: key => items.get(key) ?? null, setItem: (key, value) => items.set(key, value), removeItem: key => items.delete(key) }
}
const scope = refundAttemptScope('cashier@example.test', 'ORD-123')

test('retry preserves the original manual payout date', () => {
  const storage = tab()
  const dated = { ...attempt, body: { ...attempt.body, paymentDay: '2027-01-31' } }
  saveRefundAttempt(scope, dated, storage)
  assert.deepEqual(loadRefundAttempt(scope, storage), dated)
})

test('retry preserves cancelOrderOnSuccess flag and rejects corrupt boolean values', () => {
  const storage = tab()
  const withCancel = { ...attempt, body: { ...attempt.body, cancelOrderOnSuccess: true } }
  saveRefundAttempt(scope, withCancel, storage)
  assert.deepEqual(loadRefundAttempt(scope, storage), withCancel)
  storage.setItem(scope, JSON.stringify({ ...attempt, body: { ...attempt.body, cancelOrderOnSuccess: 'yes' } }))
  assert.equal(loadRefundAttempt(scope, storage), null)
})

test('restores the exact request only within the same tab, staff login and order', () => {
  const storage = tab()
  assert.equal(saveRefundAttempt(scope, attempt, storage), true)
  assert.deepEqual(loadRefundAttempt(refundAttemptScope(' CASHIER@example.test ', 'ORD-123'), storage), attempt)
  assert.equal(loadRefundAttempt(refundAttemptScope('other@example.test', 'ORD-123'), storage), null)
  assert.equal(loadRefundAttempt(refundAttemptScope('cashier@example.test', 'ORD-124'), storage), null)
  assert.equal(loadRefundAttempt(scope, tab()), null)
})

test('remembers confirmed receipts for read-only reconciliation and removes finished operations', () => {
  const storage = tab()
  const confirmed = { ...attempt, confirmed: true }
  saveRefundAttempt(scope, confirmed, storage)
  assert.deepEqual(loadRefundAttempt(scope, storage), confirmed)
  saveRefundAttempt(scope, null, storage)
  assert.equal(loadRefundAttempt(scope, storage), null)
})

test('refuses replay at the retention boundary and after a backwards clock change', () => {
  assert.equal(refundAttemptExpired(attempt, start + lifetime - 1), false)
  assert.equal(refundAttemptExpired(attempt, start + lifetime), true)
  assert.equal(refundAttemptExpired(attempt, start - 1), true)
})

test('corrupt or unavailable storage is handled without interrupting in-memory operations', () => {
  const storage = tab()
  for (const value of ['{', 'null', JSON.stringify({ ...attempt, createdAt: 'old' }),
    JSON.stringify({ ...attempt, body: { ...attempt.body, lines: [{}] } })]) {
    storage.setItem(scope, value)
    assert.equal(loadRefundAttempt(scope, storage), null)
  }
  assert.equal(saveRefundAttempt(scope, attempt, { setItem() { throw Error('quota') } }), false)
  assert.equal(loadRefundAttempt(scope, { getItem() { throw Error('unavailable') } }), null)
  assert.equal(saveRefundAttempt(scope, null, { removeItem() { throw Error('unavailable') } }), false)
})
