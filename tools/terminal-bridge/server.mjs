import http from 'node:http'
import { getDriver, isAllowedLanHost, TerminalMutex, validatePort } from './drivers.mjs'

const HOST = '127.0.0.1'
const PORT = Number(process.env.PORT || 17440)
const IDEMPOTENCY_TTL_MS = 10 * 60 * 1000

const mutex = new TerminalMutex()
const inFlightAborts = new Map()
const completedOps = new Map()

function isAllowedOrigin(origin) {
  if (!origin) return true
  try {
    const url = new URL(origin)
    if (
      url.hostname === 'localhost'
      || url.hostname.endsWith('.localhost')
      || url.hostname === '127.0.0.1'
      || url.hostname === '[::1]'
    ) {
      return true
    }
    if (url.protocol === 'https:' && (url.hostname === 'console.poli-valko.com' || url.hostname.endsWith('.poli-valko.com'))) {
      return true
    }
    return false
  } catch {
    return false
  }
}

function setCorsHeaders(req, res) {
  const origin = req.headers.origin
  if (origin && isAllowedOrigin(origin)) {
    res.setHeader('Access-Control-Allow-Origin', origin)
    res.setHeader('Vary', 'Origin')
  }
  res.setHeader('Access-Control-Allow-Methods', 'GET, POST, OPTIONS')
  res.setHeader('Access-Control-Allow-Headers', 'Content-Type')
  res.setHeader('Access-Control-Allow-Private-Network', 'true')
  res.setHeader('Cache-Control', 'no-store')
}

function sendJson(req, res, statusCode, payload) {
  setCorsHeaders(req, res)
  res.writeHead(statusCode, { 'Content-Type': 'application/json; charset=utf-8' })
  res.end(JSON.stringify(payload))
}

function readJsonBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = []
    let total = 0
    req.on('data', (chunk) => {
      total += chunk.length
      if (total > 64 * 1024) {
        reject(Object.assign(new Error('Завеликий запит.'), { statusCode: 413 }))
        req.destroy()
        return
      }
      chunks.push(chunk)
    })
    req.on('end', () => {
      const text = Buffer.concat(chunks).toString('utf8').trim()
      if (!text) return resolve({})
      try {
        resolve(JSON.parse(text))
      } catch {
        reject(Object.assign(new Error('Некоректний JSON у запиті.'), { statusCode: 400 }))
      }
    })
    req.on('error', reject)
  })
}

function pruneCompletedOps() {
  const cutoff = Date.now() - IDEMPOTENCY_TTL_MS
  for (const [key, value] of completedOps.entries()) {
    if (value.savedAt < cutoff) completedOps.delete(key)
  }
}

function parseTarget(body) {
  const driver = getDriver(body.driver)
  if (!driver) {
    throw Object.assign(new Error('Невідомий протокол термінала. Підтримуються: paylink, privatbank_json, custom_http.'), { statusCode: 400 })
  }
  const host = String(body.host || '').trim()
  if (!isAllowedLanHost(host)) {
    throw Object.assign(new Error(`Хост «${host}» заборонено: міст працює лише з локальними адресами (192.168.x.x, 10.x.x.x, 172.16–31.x.x, 127.0.0.1).`), { statusCode: 400 })
  }
  const port = validatePort(body.port)
  if (!port) {
    throw Object.assign(new Error('Некоректний порт термінала (1–65535).'), { statusCode: 400 })
  }
  const timeoutMs = Math.min(300_000, Math.max(5_000, Number(body.timeoutMs) || 90_000))
  return {
    driver,
    host,
    port,
    deviceId: body.deviceId ? String(body.deviceId).trim() : null,
    merchantId: body.merchantId ? String(body.merchantId).trim() : null,
    timeoutMs,
    key: `${host}:${port}`,
  }
}

export function createBridgeServer() {
  return http.createServer(async (req, res) => {
    const origin = req.headers.origin
    if (origin && !isAllowedOrigin(origin)) {
      res.writeHead(403, { 'Content-Type': 'application/json; charset=utf-8' })
      res.end(JSON.stringify({ error: 'Origin not allowed.' }))
      return
    }

    if (req.method === 'OPTIONS') {
      setCorsHeaders(req, res)
      res.writeHead(204)
      res.end()
      return
    }

    const url = new URL(req.url || '/', `http://${HOST}:${PORT}`)

    if (req.method === 'GET' && url.pathname === '/health') {
      return sendJson(req, res, 200, {
        ok: true,
        service: 'polivalko-terminal-bridge',
        version: '1.0.0',
        drivers: ['paylink', 'privatbank_json', 'custom_http'],
        busyTerminals: mutex.busyKeys(),
      })
    }

    if (req.method !== 'POST') {
      return sendJson(req, res, 405, { error: 'Method not allowed' })
    }

    try {
      const body = await readJsonBody(req)

      if (url.pathname === '/abort') {
        const opId = String(body.operationId || '').trim()
        const controller = opId ? inFlightAborts.get(opId) : null
        if (controller) {
          controller.abort()
          return sendJson(req, res, 200, { aborted: true })
        }
        return sendJson(req, res, 200, { aborted: false })
      }

      const target = parseTarget(body)

      if (url.pathname === '/discover') {
        const devices = await target.driver.discover(target)
        return sendJson(req, res, 200, { devices })
      }

      if (url.pathname === '/ping') {
        const result = await mutex.runExclusive(target.key, () => target.driver.ping(target))
        return sendJson(req, res, 200, result)
      }

      if (url.pathname === '/purchase' || url.pathname === '/refund') {
        pruneCompletedOps()
        const opKey = body.operationId ? `${url.pathname}:${String(body.operationId).trim()}` : null
        if (opKey && completedOps.has(opKey)) {
          return sendJson(req, res, 200, {
            ...completedOps.get(opKey).result,
            replayed: true,
          })
        }

        const controller = new AbortController()
        if (body.operationId) {
          inFlightAborts.set(String(body.operationId).trim(), controller)
        }
        try {
          const result = await mutex.runExclusive(target.key, () =>
            url.pathname === '/purchase'
              ? target.driver.purchase({ ...target, amountUah: body.amountUah, signal: controller.signal })
              : target.driver.refund({ ...target, amountUah: body.amountUah, rrn: body.rrn, signal: controller.signal }),
          )
          if (opKey) {
            completedOps.set(opKey, { savedAt: Date.now(), result })
          }
          return sendJson(req, res, 200, result)
        } finally {
          if (body.operationId) {
            inFlightAborts.delete(String(body.operationId).trim())
          }
        }
      }

      return sendJson(req, res, 404, { error: 'Not found' })
    } catch (err) {
      const status = Number(err?.statusCode) || 502
      return sendJson(req, res, status, {
        error: err?.message || 'Помилка зв’язку з терміналом.',
        code: err?.code || 'BRIDGE_ERROR',
      })
    }
  })
}

const isMain = process.argv[1] && new URL(`file://${process.argv[1]}`).href === import.meta.url
if (isMain) {
  const server = createBridgeServer()
  server.listen(PORT, HOST, () => {
    console.log(`[Poli-Valko Terminal Bridge] Слухаю на http://${HOST}:${PORT}`)
    console.log('[Poli-Valko Terminal Bridge] Підтримувані протоколи: PayLink (9020), ПриватБанк JSON (2000), HTTP-міст')
  })
}
