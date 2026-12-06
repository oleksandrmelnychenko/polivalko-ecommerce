import assert from 'node:assert/strict'
import test from 'node:test'
import {
  amountToKopecks,
  defaultPortForDriver,
  formatTerminalReceiptSummary,
  normalizeBridgeUrl,
  resolveTerminalForOrg,
} from './terminalClient.ts'

const sampleTerminals = [
  {
    id: 't1',
    orgId: 'org-anatolii',
    organization: 'ФОП Валко Анатолій',
    label: 'terminal anatolii',
    model: 'Castles Saturn1000',
    driver: 'paylink',
    transport: 'local_bridge',
    host: '192.168.31.120',
    port: 9020,
    deviceId: 'uid-1',
    merchantId: null,
    bridgeUrl: null,
    timeoutSeconds: 90,
    autoSendOnCard: true,
    enabled: true,
    updatedAt: '2026-12-06T00:00:00Z',
  },
  {
    id: 't2',
    orgId: 'org-vitaliy',
    organization: 'ФОП Валко Віталій',
    label: 'Castles 4099 · Віталій',
    model: 'Castles Saturn1000',
    driver: 'paylink',
    transport: 'local_bridge',
    host: '192.168.31.137',
    port: 9020,
    deviceId: 'uid-2',
    merchantId: null,
    bridgeUrl: null,
    timeoutSeconds: 90,
    autoSendOnCard: true,
    enabled: true,
    updatedAt: '2026-12-06T00:00:00Z',
  },
  {
    id: 't3',
    orgId: 'org-disabled',
    organization: 'Вимкнений',
    label: 'old terminal',
    model: null,
    driver: 'privatbank_json',
    transport: 'local_bridge',
    host: '192.168.31.99',
    port: 2000,
    deviceId: null,
    merchantId: null,
    bridgeUrl: null,
    timeoutSeconds: 90,
    autoSendOnCard: false,
    enabled: false,
    updatedAt: '2026-12-06T00:00:00Z',
  },
]

test('resolveTerminalForOrg matches exact FOP and ignores disabled terminals', () => {
  assert.equal(resolveTerminalForOrg(sampleTerminals, 'org-vitaliy')?.id, 't2')
  assert.equal(resolveTerminalForOrg(sampleTerminals, 'org-anatolii')?.id, 't1')
  assert.equal(resolveTerminalForOrg(sampleTerminals, 'org-disabled'), null)
  assert.equal(resolveTerminalForOrg(sampleTerminals, 'unknown-org'), null)
  assert.equal(resolveTerminalForOrg([sampleTerminals[1]], 'unknown-org')?.id, 't2')
})

test('defaultPortForDriver and normalizeBridgeUrl return canonical defaults', () => {
  assert.equal(defaultPortForDriver('paylink'), 9020)
  assert.equal(defaultPortForDriver('privatbank_json'), 2000)
  assert.equal(defaultPortForDriver('custom_http'), 8080)
  assert.equal(normalizeBridgeUrl(''), 'http://127.0.0.1:17440')
  assert.equal(normalizeBridgeUrl('http://127.0.0.1:17440///'), 'http://127.0.0.1:17440')
})

test('amountToKopecks converts UAH safely', () => {
  assert.equal(amountToKopecks(19.99), 1999)
  assert.equal(amountToKopecks(0), null)
  assert.equal(amountToKopecks(-1), null)
})

test('formatTerminalReceiptSummary formats card mask, RRN, and auth code', () => {
  const text = formatTerminalReceiptSummary({
    approved: true,
    amountUah: 100,
    terminalId: '4099',
    rrn: '434100112233',
    authCode: '654321',
    cardMask: '516875******4099',
    cardName: 'Mastercard',
    paymentSystem: 'MASTERCARD',
    receiptNo: '12',
    acquirer: 'ПУМБ',
    commission: 0,
  })
  assert.equal(text, '516875******4099 · RRN 434100112233 · код 654321')
})
