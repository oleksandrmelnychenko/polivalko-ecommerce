import assert from 'node:assert/strict'
import test from 'node:test'
import { refundAvailabilityChanged, refundConfirmationPending } from './refundAvailability.ts'

test('refreshes stale refund quantities and financial limits after a rejected submission', () => {
  for (const code of ['ordering.refund_not_available', 'ordering.refund_limit', 'ordering.concurrent_update']) {
    assert.equal(refundAvailabilityChanged({ code }), true)
  }
  assert.equal(refundAvailabilityChanged({ code: 'validation.failed', errors: { lines: ['quantity changed'] } }), true)
})

test('an intermediary rejecting a replay cannot resolve the previous refund', () => {
  for (const status of [401, 403, 429]) {
    assert.equal(refundConfirmationPending(status, undefined, true), true)
    assert.equal(refundConfirmationPending(status, undefined, false), false)
  }
  assert.equal(refundConfirmationPending(409, { code: 'idempotency.in_progress' }, false), true)
  assert.equal(refundConfirmationPending(409, { code: 'ordering.refund_limit' }, true), false)
  assert.equal(refundConfirmationPending(503, undefined, false), true)
})

test('preserves the draft for unrelated account, reason, and idempotency errors', () => {
  for (const problem of [undefined, { code: 'ordering.invalid_account' }, { code: 'idempotency.in_progress' }, { errors: { reason: ['required'] } }]) {
    assert.equal(refundAvailabilityChanged(problem), false)
  }
})
