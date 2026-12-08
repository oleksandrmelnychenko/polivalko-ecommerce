import assert from 'node:assert/strict'
import http from 'node:http'
import net from 'node:net'
import test from 'node:test'
import {
  isAllowedLanHost,
  parsePayLinkJson,
  payLinkDriver,
  privatBankJsonDriver,
  TerminalMutex,
  toKopecks,
} from './drivers.mjs'
import { createBridgeServer } from './server.mjs'

test('isAllowedLanHost permits RFC1918 + loopback and rejects public hosts', () => {
  assert.equal(isAllowedLanHost('192.168.31.137'), true)
  assert.equal(isAllowedLanHost('10.0.0.5'), true)
  assert.equal(isAllowedLanHost('172.16.1.20'), true)
  assert.equal(isAllowedLanHost('127.0.0.1'), true)
  assert.equal(isAllowedLanHost('localhost'), true)
  assert.equal(isAllowedLanHost('8.8.8.8'), false)
  assert.equal(isAllowedLanHost('172.32.0.1'), false)
  assert.equal(isAllowedLanHost('example.com'), false)
  assert.equal(isAllowedLanHost('http://192.168.31.137'), false)
})

test('toKopecks rounds cleanly and rejects non-positive amounts', () => {
  assert.equal(toKopecks(125.45), 12545)
  assert.equal(toKopecks(0.01), 1)
  assert.equal(toKopecks(0), null)
  assert.equal(toKopecks(-10), null)
  assert.equal(toKopecks('abc'), null)
})

test('parsePayLinkJson handles normal and double-encoded JSON', () => {
  assert.deepEqual(parsePayLinkJson('{"success":true}'), { success: true })
  assert.deepEqual(parsePayLinkJson('"{\\"id\\":\\"abc\\"}"'), { id: 'abc' })
})

test('TerminalMutex rejects concurrent operations on same terminal and releases cleanly', async () => {
  const mutex = new TerminalMutex()
  let releaseFirst
  const first = mutex.runExclusive('192.168.31.137:9020', () => new Promise((r) => { releaseFirst = r }))
  assert.equal(mutex.isBusy('192.168.31.137:9020'), true)
  await assert.rejects(
    () => mutex.runExclusive('192.168.31.137:9020', async () => 'second'),
    (err) => err.code === 'TERMINAL_BUSY' && err.statusCode === 409,
  )
  releaseFirst('done')
  assert.equal(await first, 'done')
  assert.equal(mutex.isBusy('192.168.31.137:9020'), false)
})

test('payLinkDriver discovers, pings, and executes purchase against mock PayLink terminal', async () => {
  const calls = []
  const mockServer = http.createServer((req, res) => {
    const chunks = []
    req.on('data', (c) => chunks.push(c))
    req.on('end', () => {
      const body = chunks.length ? JSON.parse(Buffer.concat(chunks).toString('utf8')) : null
      calls.push({ method: req.method, url: req.url, body })
      res.writeHead(200, { 'Content-Type': 'application/json' })
      if (req.url === '/api/devices/') {
        res.end(JSON.stringify([{ id: 'ecf0c0b8-147a-4f72-a762-9d317c2d37ef', name: 'Castles 4099', model: 'Castles Saturn1000', protocol: 'paylink', connected: true }]))
      } else if (req.url === '/api/pos/ecf0c0b8-147a-4f72-a762-9d317c2d37ef/ping') {
        res.end(JSON.stringify({ success: true }))
      } else if (req.url === '/api/pos/ecf0c0b8-147a-4f72-a762-9d317c2d37ef/purchase') {
        res.end(JSON.stringify({
          success: true,
          result: {
            terminal: '4099',
            rrn: '434115000123',
            card_mask: '516875******4099',
            card_name: 'Mastercard',
            auth_code: '987654',
            payment_system: 'MASTERCARD',
            receipt_no: '0042',
          },
        }))
      } else {
        res.writeHead(404)
        res.end('{}')
      }
    })
  })

  await new Promise((r) => mockServer.listen(0, '127.0.0.1', r))
  const { port } = mockServer.address()

  try {
    const devices = await payLinkDriver.discover({ host: '127.0.0.1', port })
    assert.equal(devices.length, 1)
    assert.equal(devices[0].id, 'ecf0c0b8-147a-4f72-a762-9d317c2d37ef')

    const ping = await payLinkDriver.ping({ host: '127.0.0.1', port, deviceId: '' })
    assert.equal(ping.ok, true)
    assert.equal(ping.deviceId, 'ecf0c0b8-147a-4f72-a762-9d317c2d37ef')

    const receipt = await payLinkDriver.purchase({ host: '127.0.0.1', port, deviceId: '', amountUah: 349.5 })
    assert.equal(receipt.approved, true)
    assert.equal(receipt.rrn, '434115000123')
    assert.equal(receipt.authCode, '987654')
    assert.equal(receipt.cardMask, '516875******4099')

    const purchaseCall = calls.find((c) => c.url.endsWith('/purchase'))
    assert.deepEqual(purchaseCall.body, { amount: 34950 })
  } finally {
    await new Promise((r) => mockServer.close(r))
  }
})

test('privatBankJsonDriver parses null-delimited TCP JSON purchase frames skipping ServiceMessage', async () => {
  const received = []
  const tcpServer = net.createServer((socket) => {
    socket.on('data', (chunk) => {
      const msg = JSON.parse(chunk.toString('utf8').replace(/\0+$/, ''))
      received.push(msg)
      socket.write(`${JSON.stringify({ method: 'ServiceMessage', msgType: 'tapCard' })}\0`)
      socket.write(`${JSON.stringify({
        method: 'Purchase',
        error: false,
        params: {
          terminalId: 'S1K04099',
          rrn: '998877665544',
          approvalCode: '123456',
          pan: '414949******1111',
          paymentSystem: 'VISA',
          invoiceNumber: '000088',
        },
      })}\0`)
    })
  })

  await new Promise((r) => tcpServer.listen(0, '127.0.0.1', r))
  const { port } = tcpServer.address()

  try {
    const receipt = await privatBankJsonDriver.purchase({
      host: '127.0.0.1',
      port,
      merchantId: '1',
      amountUah: 199.9,
      timeoutMs: 5000,
    })
    assert.equal(receipt.approved, true)
    assert.equal(receipt.rrn, '998877665544')
    assert.equal(receipt.authCode, '123456')
    assert.equal(received[0].method, 'Purchase')
    assert.equal(received[0].params.amount, '199.90')
  } finally {
    await new Promise((r) => tcpServer.close(r))
  }
})

test('bridge CORS allows localhost, *.localhost, 127.0.0.1, [::1] and rejects untrusted origins', async () => {
  const server = createBridgeServer()
  await new Promise((r) => server.listen(0, '127.0.0.1', r))
  const { port } = server.address()

  const requestHealth = (origin) => new Promise((resolve, reject) => {
    const req = http.request(
      { host: '127.0.0.1', port, path: '/health', method: 'GET', headers: origin ? { Origin: origin } : {} },
      (res) => {
        res.resume()
        res.on('end', () => resolve({ status: res.statusCode, allowOrigin: res.headers['access-control-allow-origin'] }))
      },
    )
    req.on('error', reject)
    req.end()
  })

  try {
    for (const origin of [
      'http://localhost:3001',
      'http://console.localhost:3001',
      'http://sub.console.localhost:5173',
      'http://127.0.0.1:3001',
      'http://[::1]:3001',
      'https://console.poli-valko.com',
    ]) {
      const res = await requestHealth(origin)
      assert.equal(res.status, 200, `Expected 200 for ${origin}`)
      assert.equal(res.allowOrigin, origin, `Expected ACAO header for ${origin}`)
    }

    const blocked = await requestHealth('https://evil.example')
    assert.equal(blocked.status, 403)
    assert.equal(blocked.allowOrigin, undefined)
  } finally {
    await new Promise((r) => server.close(r))
  }
})
