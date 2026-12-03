import assert from 'node:assert/strict'
import test from 'node:test'
import { formatPayoutNet } from './payoutFormat.ts'

const plain = fixed => fixed + ' грн'

test('a payout with no net movement says there was none, whatever the number type', () => {
  for (const value of [0, '0', '0.00', -0]) assert.equal(formatPayoutNet(value, plain), 'Без руху коштів')
})

test('a negative payout is a debit shown as a positive amount', () => {
  assert.equal(formatPayoutNet(-400, plain), 'Списано 400.00 грн')
  assert.equal(formatPayoutNet('-400.00', plain), 'Списано 400.00 грн')
})

test('a positive payout is a credit', () => {
  assert.equal(formatPayoutNet(980, plain), 'Зараховано 980.00 грн')
  assert.equal(formatPayoutNet('980.5', plain), 'Зараховано 980.50 грн')
})
