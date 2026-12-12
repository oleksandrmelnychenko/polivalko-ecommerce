import crypto from 'node:crypto'
import fs from 'node:fs'
import http from 'node:http'
import path from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'
import {
  getDriver,
  isAllowedLanHost,
  TerminalMutex,
  validateDeviceId,
  validatePort,
} from './drivers.mjs'

const HOST = '127.0.0.1'
const PORT = Number(process.env.PORT || 17440)
const IDEMPOTENCY_TTL_MS = 10 * 60 * 1000
const MAX_COMPLETED_OPS = 500
const MAX_CONCURRENT_DISCOVER = 2
const MAX_TIMEOUT_MS = 180_000
const DEFAULT_ALLOWED_ORIGIN = 'https://console.poli-valko.com'
const BRIDGE_DIR = path.dirname(fileURLToPath(import.meta.url))
const DEFAULT_TOKEN_FILE = path.join(BRIDGE_DIR, 'bridge-token')

const SAFE_ERROR_CODES = new Set([
  'AUTH_REQUIRED',
  'ORIGIN_NOT_ALLOWED',
  'HOST_NOT_ALLOWED',
  'TARGET_NOT_ALLOWED',
  'VALIDATION_ERROR',
  'TERMINAL_BUSY',
  'TERMINAL_DECLINED',
  'TIMEOUT',
  'ABORTED',
  'NO_DEVICES',
  'RESPONSE_TOO_LARGE',
  'DNS_LOOKUP_FAILED',
  'TOO_MANY_REQUESTS',
  'BRIDGE_ERROR',
])

export function loadOrCreateBridgeToken(tokenFile = DEFAULT_TOKEN_FILE) {
  const fromEnv = (process.env.BRIDGE_TOKEN || '').trim()
  if (fromEnv.length >= 32) {
    return { token: fromEnv, source: 'env' }
  }
  try {
    const existing = fs.readFileSync(tokenFile, 'utf8').trim()
    if (/^[0-9a-f]{64}$/i.test(existing)) {
      try {
        fs.chmodSync(tokenFile, 0o600)
      } catch {
        // best-effort on Windows
      }
      return { token: existing, source: tokenFile }
    }
  } catch {
    // file does not exist yet
  }

  const generated = crypto.randomBytes(32).toString('hex')
  const tmpFile = `${tokenFile}.${process.pid}.${crypto.randomBytes(6).toString('hex')}.tmp`
  fs.writeFileSync(tmpFile, `${generated}\n`, { encoding: 'utf8', mode: 0o600 })
  try {
    fs.chmodSync(tmpFile, 0o600)
  } catch {
    // best-effort on Windows
  }
  fs.renameSync(tmpFile, tokenFile)
  try {
    fs.chmodSync(tokenFile, 0o600)
  } catch {
    // best-effort on Windows
  }
  return { token: generated, source: tokenFile }
}

function timingSafeEquals(a, b) {
  if (typeof a !== 'string' || typeof b !== 'string') return false
  const bufA = Buffer.from(a, 'utf8')
  const bufB = Buffer.from(b, 'utf8')
  if (bufA.length !== bufB.length || bufA.length === 0) return false
  return crypto.timingSafeEqual(bufA, bufB)
}

function parseExtraOrigins(raw) {
  const allowed = new Set([DEFAULT_ALLOWED_ORIGIN])
  if (!raw) return allowed
  for (const item of String(raw).split(',')) {
    const trimmed = item.trim()
    if (!trimmed) continue
    try {
      const parsed = new URL(trimmed)
      if (parsed.protocol === 'https:' || parsed.protocol === 'http:') {
        allowed.add(parsed.origin)
      }
    } catch {
      // ignore invalid origin entries
    }
  }
  return allowed
}

function parseAllowedTargets(raw) {
  if (!raw) return null
  const targets = new Set()
  for (const item of String(raw).split(',')) {
    const trimmed = item.trim().toLowerCase()
    if (trimmed) targets.add(trimmed)
  }
  return targets.size > 0 ? targets : null
}

function isLocalDevOrigin(origin) {
  try {
    const url = new URL(origin)
    if (url.protocol !== 'http:' && url.protocol !== 'https:') return false
    return (
      url.hostname === 'localhost'
      || url.hostname === 'console.localhost'
      || url.hostname === '127.0.0.1'
      || url.hostname === '[::1]'
    )
  } catch {
    return false
  }
}

function isAllowedHostHeader(hostHeader, expectedPort) {
  if (typeof hostHeader !== 'string') return false
  const normalized = hostHeader.trim().toLowerCase()
  if (!normalized) return false
  const allowed = new Set([
    `127.0.0.1:${expectedPort}`,
    `localhost:${expectedPort}`,
  ])
  if (expectedPort === 80) {
    allowed.add('127.0.0.1')
    allowed.add('localhost')
  }
  return allowed.has(normalized)
}

function readJsonBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = []
    let total = 0
    req.on('data', (chunk) => {
      total += chunk.length
      if (total > 64 * 1024) {
        reject(Object.assign(new Error('Завеликий запит.'), { code: 'VALIDATION_ERROR', statusCode: 413 }))
        req.destroy()
        return
      }
      chunks.push(chunk)
    })
    req.on('end', () => {
      const text = Buffer.concat(chunks).toString('utf8').trim()
      if (!text) return resolve({})
      try {
        const parsed = JSON.parse(text)
        if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
          reject(Object.assign(new Error('Очікувався JSON-об’єкт.'), { code: 'VALIDATION_ERROR', statusCode: 400 }))
          return
        }
        resolve(parsed)
      } catch {
        reject(Object.assign(new Error('Некоректний JSON у запиті.'), { code: 'VALIDATION_ERROR', statusCode: 400 }))
      }
    })
    req.on('error', reject)
  })
}

export function createBridgeServer(options = {}) {
  const mutex = new TerminalMutex()
  const inFlightAborts = new Map()
  const completedOps = new Map()
  let activeDiscoveries = 0

  const allowLocalOrigins = Boolean(
    options.allowLocalOrigins
    ?? (process.argv.includes('--dev') || process.env.BRIDGE_ALLOW_LOCAL_ORIGINS === '1'),
  )
  const allowRefundWithoutRrn = Boolean(
    options.allowRefundWithoutRrn ?? (process.env.BRIDGE_ALLOW_REFUND_WITHOUT_RRN === '1'),
  )
  const allowedOrigins = parseExtraOrigins(options.allowedOrigins ?? process.env.BRIDGE_ALLOWED_ORIGINS)
  const allowedTargets = parseAllowedTargets(options.allowedTargets ?? process.env.BRIDGE_ALLOWED_TARGETS)
  const authToken = typeof options.authToken === 'string' && options.authToken.length > 0
    ? options.authToken
    : crypto.randomBytes(32).toString('hex')

  function isAllowedOrigin(origin) {
    if (!origin) return true
    try {
      const url = new URL(origin)
      if (allowedOrigins.has(url.origin)) return true
      if (allowLocalOrigins && isLocalDevOrigin(url.origin)) return true
      return false
    } catch {
      return false
    }
  }

  function hasValidToken(req) {
    const header = req.headers['x-bridge-token']
    if (typeof header !== 'string') return false
    return timingSafeEquals(header.trim(), authToken)
  }

  function setCorsHeaders(req, res) {
    const origin = req.headers.origin
    if (origin && isAllowedOrigin(origin)) {
      res.setHeader('Access-Control-Allow-Origin', origin)
      res.setHeader('Vary', 'Origin')
      res.setHeader('Access-Control-Allow-Private-Network', 'true')
    }
    res.setHeader('Access-Control-Allow-Methods', 'GET, POST, OPTIONS')
    res.setHeader('Access-Control-Allow-Headers', 'Content-Type, X-Bridge-Token')
    res.setHeader('Cache-Control', 'no-store')
    res.setHeader('X-Content-Type-Options', 'nosniff')
  }

  function sendJson(req, res, statusCode, payload) {
    setCorsHeaders(req, res)
    res.writeHead(statusCode, { 'Content-Type': 'application/json; charset=utf-8' })
    res.end(JSON.stringify(payload))
  }

  function pruneCompletedOps() {
    const cutoff = Date.now() - IDEMPOTENCY_TTL_MS
    for (const [key, value] of completedOps.entries()) {
      if (value.savedAt < cutoff) completedOps.delete(key)
    }
    while (completedOps.size > MAX_COMPLETED_OPS) {
      const oldestKey = completedOps.keys().next().value
      if (oldestKey === undefined) break
      completedOps.delete(oldestKey)
    }
  }

  function parseTarget(body) {
    const driver = getDriver(body.driver)
    if (!driver) {
      throw Object.assign(
        new Error('Невідомий протокол термінала. Підтримуються: paylink, privatbank_json, custom_http.'),
        { code: 'VALIDATION_ERROR', statusCode: 400 },
      )
    }
    const host = String(body.host || '').trim().toLowerCase()
    if (!isAllowedLanHost(host)) {
      throw Object.assign(
        new Error('Хост заборонено: міст працює лише з локальними адресами (192.168.x.x, 10.x.x.x, 172.16–31.x.x, 127.0.0.1).'),
        { code: 'HOST_NOT_ALLOWED', statusCode: 400 },
      )
    }
    const port = validatePort(body.port)
    if (!port) {
      throw Object.assign(new Error('Некоректний порт термінала (1–65535).'), {
        code: 'VALIDATION_ERROR',
        statusCode: 400,
      })
    }
    const key = `${host}:${port}`
    if (allowedTargets && !allowedTargets.has(key)) {
      throw Object.assign(
        new Error(`Термінал ${key} не входить до списку дозволених (BRIDGE_ALLOWED_TARGETS).`),
        { code: 'TARGET_NOT_ALLOWED', statusCode: 403 },
      )
    }
    const deviceId = validateDeviceId(body.deviceId)
    const merchantId = body.merchantId ? String(body.merchantId).trim().slice(0, 64) : null
    const timeoutMs = Math.min(MAX_TIMEOUT_MS, Math.max(5_000, Number(body.timeoutMs) || 90_000))
    return {
      driver,
      host,
      port,
      deviceId,
      merchantId,
      timeoutMs,
      key,
    }
  }

  const server = http.createServer(async (req, res) => {
    try {
      const localPort = req.socket?.localPort || PORT
      if (!isAllowedHostHeader(req.headers.host, localPort)) {
        res.writeHead(403, { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store' })
        res.end(JSON.stringify({ error: 'Host header not allowed.', code: 'HOST_NOT_ALLOWED' }))
        return
      }

      const origin = req.headers.origin
      if (origin && !isAllowedOrigin(origin)) {
        res.writeHead(403, { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store' })
        res.end(JSON.stringify({ error: 'Origin not allowed.', code: 'ORIGIN_NOT_ALLOWED' }))
        return
      }

      if (req.method === 'OPTIONS') {
        setCorsHeaders(req, res)
        res.writeHead(204)
        res.end()
        return
      }

      let url
      try {
        url = new URL(req.url || '/', `http://${HOST}:${localPort}`)
      } catch {
        return sendJson(req, res, 400, { error: 'Некоректна адреса запиту.', code: 'VALIDATION_ERROR' })
      }

      if (req.method === 'GET' && url.pathname === '/health') {
        const authenticated = hasValidToken(req)
        return sendJson(req, res, 200, {
          ok: true,
          service: 'polivalko-terminal-bridge',
          version: '1.1.0',
          authRequired: true,
          authenticated,
          ...(authenticated
            ? {
                drivers: ['paylink', 'privatbank_json', 'custom_http'],
                busyTerminals: mutex.busyKeys(),
              }
            : {}),
        })
      }

      if (!hasValidToken(req)) {
        return sendJson(req, res, 401, {
          error: 'Потрібен дійсний токен спарювання локального моста (X-Bridge-Token).',
          code: 'AUTH_REQUIRED',
        })
      }

      if (req.method !== 'POST') {
        return sendJson(req, res, 405, { error: 'Method not allowed', code: 'VALIDATION_ERROR' })
      }

      const contentType = String(req.headers['content-type'] || '').toLowerCase()
      if (!contentType.startsWith('application/json')) {
        return sendJson(req, res, 415, {
          error: 'Очікується заголовок Content-Type: application/json.',
          code: 'VALIDATION_ERROR',
        })
      }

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
        if (activeDiscoveries >= MAX_CONCURRENT_DISCOVER) {
          return sendJson(req, res, 429, {
            error: 'Забагато одночасних запитів пошуку терміналів. Спробуйте за кілька секунд.',
            code: 'TOO_MANY_REQUESTS',
          })
        }
        activeDiscoveries += 1
        try {
          const devices = await target.driver.discover(target)
          return sendJson(req, res, 200, { devices })
        } finally {
          activeDiscoveries -= 1
        }
      }

      if (url.pathname === '/ping') {
        const result = await mutex.runExclusive(target.key, () => target.driver.ping(target))
        return sendJson(req, res, 200, result)
      }

      if (url.pathname === '/purchase' || url.pathname === '/refund') {
        if (url.pathname === '/refund' && !allowRefundWithoutRrn) {
          const rrn = typeof body.rrn === 'string' ? body.rrn.trim() : ''
          if (!rrn) {
            return sendJson(req, res, 400, {
              error: 'Для повернення коштів на терміналі обов’язково вкажіть RRN оригінальної операції.',
              code: 'VALIDATION_ERROR',
            })
          }
        }

        pruneCompletedOps()
        const opId = body.operationId ? String(body.operationId).trim().slice(0, 128) : ''
        const opKey = opId ? `${url.pathname}:${opId}` : null
        if (opKey && completedOps.has(opKey)) {
          return sendJson(req, res, 200, {
            ...completedOps.get(opKey).result,
            replayed: true,
          })
        }

        const controller = new AbortController()
        const result = await mutex.runExclusive(target.key, async () => {
          if (opId) {
            inFlightAborts.set(opId, controller)
          }
          try {
            return url.pathname === '/purchase'
              ? await target.driver.purchase({ ...target, amountUah: body.amountUah, signal: controller.signal })
              : await target.driver.refund({ ...target, amountUah: body.amountUah, rrn: body.rrn, signal: controller.signal })
          } finally {
            if (opId && inFlightAborts.get(opId) === controller) {
              inFlightAborts.delete(opId)
            }
          }
        })
        if (opKey) {
          completedOps.set(opKey, { savedAt: Date.now(), result })
          pruneCompletedOps()
        }
        return sendJson(req, res, 200, result)
      }

      return sendJson(req, res, 404, { error: 'Not found', code: 'VALIDATION_ERROR' })
    } catch (err) {
      const status = Number(err?.statusCode) || 502
      const safeCode = typeof err?.code === 'string' && SAFE_ERROR_CODES.has(err.code)
        ? err.code
        : 'BRIDGE_ERROR'
      const safeMessage = safeCode !== 'BRIDGE_ERROR' && err?.message
        ? String(err.message)
        : 'Не вдалося зв’язатися з банківським терміналом. Перевірте живлення та локальну мережу.'
      if (!res.headersSent) {
        return sendJson(req, res, status, {
          error: safeMessage,
          code: safeCode,
        })
      }
      res.destroy()
    }
  })

  server.headersTimeout = 10_000
  server.requestTimeout = 200_000
  server.keepAliveTimeout = 5_000
  server.bridgeToken = authToken
  return server
}

const isMain = Boolean(process.argv[1]) && pathToFileURL(path.resolve(process.argv[1])).href === import.meta.url
if (isMain) {
  const { token, source } = loadOrCreateBridgeToken()
  const server = createBridgeServer({ authToken: token })
  server.listen(PORT, HOST, () => {
    console.log(`[Poli-Valko Terminal Bridge] Слухаю на http://${HOST}:${PORT}`)
    console.log('[Poli-Valko Terminal Bridge] Підтримувані протоколи: PayLink (9020), ПриватБанк JSON (2000), HTTP-міст')
    console.log(`[Poli-Valko Terminal Bridge] Токен спарювання (${source}):`)
    console.log(`  ${token}`)
    console.log('[Poli-Valko Terminal Bridge] Скопіюйте цей токен у консолі: Налаштування → Оплата й чеки → Банківські термінали.')
  })
}
