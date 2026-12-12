import assert from 'node:assert/strict'
import http from 'node:http'
import net from 'node:net'
import test from 'node:test'
import {
  customHttpDriver,
  isAllowedLanHost,
  parsePayLinkJson,
  payLinkDriver,
  privatBankJsonDriver,
  TerminalMutex,
  toKopecks,
  validateDeviceId,
} from './drivers.mjs'
import { createBridgeServer } from './server.mjs'

test('isAllowedLanHost permits RFC1918 + loopback and rejects public, octal, and link-local hosts', () => {
  assert.equal(isAllowedLanHost('192.168.31.137'), true)
  assert.equal(isAllowedLanHost('10.0.0.5'), true)
  assert.equal(isAllowedLanHost('172.16.1.20'), true)
  assert.equal(isAllowedLanHost('127.0.0.1'), true)
  assert.equal(isAllowedLanHost('localhost'), true)
  assert.equal(isAllowedLanHost('::1'), true)
  assert.equal(isAllowedLanHost('terminal.local'), true)

  // Security rejections: public IPs, octal IPv4, link-local IMDS, malformed hostnames
  assert.equal(isAllowedLanHost('8.8.8.8'), false)
  assert.equal(isAllowedLanHost('172.32.0.1'), false)
  assert.equal(isAllowedLanHost('169.254.169.254'), false)
  assert.equal(isAllowedLanHost('010.010.010.010'), false)
  assert.equal(isAllowedLanHost('0127.0.0.1'), false)
  assert.equal(isAllowedLanHost('192.168.01.1'), false)
  assert.equal(isAllowedLanHost('example.com'), false)
  assert.equal(isAllowedLanHost('.local'), false)
  assert.equal(isAllowedLanHost('a..b.local'), false)
  assert.equal(isAllowedLanHost('http://192.168.31.137'), false)
})

test('toKopecks rounds cleanly and rejects non-positive or excessive amounts', () => {
  assert.equal(toKopecks(125.45), 12545)
  assert.equal(toKopecks(0.01), 1)
  assert.equal(toKopecks(1_000_000), 100_000_000)
  assert.equal(toKopecks(1_000_000.01), null)
  assert.equal(toKopecks(0), null)
  assert.equal(toKopecks(-10), null)
  assert.equal(toKopecks('abc'), null)
})

test('validateDeviceId accepts safe IDs and rejects traversal or slashes', () => {
  assert.equal(validateDeviceId('ecf0c0b8-147a-4f72-a762-9d317c2d37ef'), 'ecf0c0b8-147a-4f72-a762-9d317c2d37ef')
  assert.equal(validateDeviceId(''), null)
  assert.throws(() => validateDeviceId('../admin'), /deviceId/)
  assert.throws(() => validateDeviceId('dev/1'), /deviceId/)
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
    assert.equal('raw' in receipt, false)

    const purchaseCall = calls.find((c) => c.url.endsWith('/purchase'))
    assert.deepEqual(purchaseCall.body, { amount: 34950 })
  } finally {
    await new Promise((r) => mockServer.close(r))
  }
})

test('customHttpDriver rejects arbitrary 200 non-approved HTML/JSON responses', async () => {
  const mockServer = http.createServer((req, res) => {
    res.writeHead(200, { 'Content-Type': 'text/html' })
    res.end('<html><body>Router Admin Secret</body></html>')
  })
  await new Promise((r) => mockServer.listen(0, '127.0.0.1', r))
  const { port } = mockServer.address()

  try {
    await assert.rejects(
      () => customHttpDriver.purchase({ host: '127.0.0.1', port, amountUah: 100 }),
      (err) => err.code === 'TERMINAL_DECLINED' && !String(err.message).includes('Router Admin Secret'),
    )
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

function sendRawRequest(port, { method = 'GET', path = '/health', headers = {}, body = null }) {
  return new Promise((resolve, reject) => {
    const req = http.request({ host: '127.0.0.1', port, path, method, headers }, (res) => {
      const chunks = []
      res.on('data', (c) => chunks.push(c))
      res.on('end', () => {
        const text = Buffer.concat(chunks).toString('utf8')
        let json = null
        try {
          json = JSON.parse(text)
        } catch {
          // ignore
        }
        resolve({ status: res.statusCode, headers: res.headers, json, text })
      })
    })
    req.on('error', reject)
    if (body !== null) req.write(body)
    req.end()
  })
}

test('bridge enforces strict Origin, Host header, X-Bridge-Token, Content-Type, and RRN on refund', async () => {
  const token = 'a'.repeat(64)
  const prodServer = createBridgeServer({ authToken: token, allowLocalOrigins: false })
  await new Promise((r) => prodServer.listen(0, '127.0.0.1', r))
  const { port } = prodServer.address()

  try {
    // 1. Default production CORS allows exact console.poli-valko.com only
    const okProd = await sendRawRequest(port, {
      path: '/health',
      headers: { Origin: 'https://console.poli-valko.com' },
    })
    assert.equal(okProd.status, 200)
    assert.equal(okProd.headers['access-control-allow-origin'], 'https://console.poli-valko.com')
    assert.equal(okProd.json.authenticated, false)
    assert.equal(okProd.json.busyTerminals, undefined)

    // Storefront subdomain & localhost rejected in default mode
    for (const badOrigin of [
      'https://www.poli-valko.com',
      'https://evil.poli-valko.com',
      'http://localhost:3001',
      'https://evil.example',
    ]) {
      const blocked = await sendRawRequest(port, { path: '/health', headers: { Origin: badOrigin } })
      assert.equal(blocked.status, 403, `Expected 403 for ${badOrigin}`)
      assert.equal(blocked.headers['access-control-allow-origin'], undefined)
    }

    // 2. Host header check blocks DNS rebinding
    const rebind = await sendRawRequest(port, {
      path: '/health',
      headers: { Host: `attacker.example:${port}` },
    })
    assert.equal(rebind.status, 403)

    // 3. Authenticated /health reveals drivers & busyTerminals
    const authHealth = await sendRawRequest(port, {
      path: '/health',
      headers: { 'X-Bridge-Token': token },
    })
    assert.equal(authHealth.status, 200)
    assert.equal(authHealth.json.authenticated, true)
    assert.ok(Array.isArray(authHealth.json.busyTerminals))

    // 4. Operational routes require X-Bridge-Token
    const unauthPost = await sendRawRequest(port, {
      method: 'POST',
      path: '/abort',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ operationId: 'op-1' }),
    })
    assert.equal(unauthPost.status, 401)

    // 5. POST requires Content-Type: application/json
    const badCt = await sendRawRequest(port, {
      method: 'POST',
      path: '/abort',
      headers: { 'X-Bridge-Token': token, 'Content-Type': 'text/plain' },
      body: '{}',
    })
    assert.equal(badCt.status, 415)

    // 6. Refund requires non-empty RRN by default
    const refundNoRrn = await sendRawRequest(port, {
      method: 'POST',
      path: '/refund',
      headers: { 'X-Bridge-Token': token, 'Content-Type': 'application/json' },
      body: JSON.stringify({ driver: 'paylink', host: '127.0.0.1', port: 9020, amountUah: 10 }),
    })
    assert.equal(refundNoRrn.status, 400)
    assert.equal(refundNoRrn.json.code, 'VALIDATION_ERROR')

    // 7. Malformed URL does not crash server
    const badUrl = await sendRawRequest(port, {
      path: '/%E0%A4%A',
      headers: { 'X-Bridge-Token': token },
    })
    assert.ok(badUrl.status === 400 || badUrl.status === 405)
  } finally {
    await new Promise((r) => prodServer.close(r))
  }
})

test('bridge in dev mode permits local dev origins while still rejecting untrusted external origins', async () => {
  const devServer = createBridgeServer({ allowLocalOrigins: true })
  await new Promise((r) => devServer.listen(0, '127.0.0.1', r))
  const { port } = devServer.address()

  try {
    for (const origin of [
      'http://localhost:3001',
      'http://console.localhost:3001',
      'http://127.0.0.1:3001',
      'http://[::1]:3001',
      'https://console.poli-valko.com',
    ]) {
      const res = await sendRawRequest(port, { path: '/health', headers: { Origin: origin } })
      assert.equal(res.status, 200, `Expected 200 for ${origin}`)
      assert.equal(res.headers['access-control-allow-origin'], origin)
    }

    const blockedStorefront = await sendRawRequest(port, {
      path: '/health',
      headers: { Origin: 'https://www.poli-valko.com' },
    })
    assert.equal(blockedStorefront.status, 403)
  } finally {
    await new Promise((r) => devServer.close(r))
  }
})
