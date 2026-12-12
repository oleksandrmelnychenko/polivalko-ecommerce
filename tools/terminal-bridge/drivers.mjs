import dns from 'node:dns/promises'
import http from 'node:http'
import net from 'node:net'

export const MAX_AMOUNT_UAH = 1_000_000
export const MAX_RESPONSE_BYTES = 1024 * 1024 // 1 MiB
const MDNS_LOCAL_RE = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)*\.local$/
const DEVICE_ID_RE = /^[A-Za-z0-9._:-]{1,120}$/

/**
 * Checks whether a canonical dotted-decimal IPv4 address belongs to
 * RFC1918 private LAN or loopback (127.0.0.0/8).
 * Explicitly rejects leading-zero/octal encodings (via net.isIPv4)
 * and link-local / cloud metadata (169.254.0.0/16).
 */
export function isPrivateLanIpv4(ip) {
  if (typeof ip !== 'string' || !net.isIPv4(ip)) return false
  const parts = ip.split('.')
  if (parts.length !== 4) return false
  // Guard against leading zeroes even if a runtime's net.isIPv4 changes.
  if (parts.some((p) => p.length > 1 && p.startsWith('0'))) return false
  const [a, b] = parts.map(Number)
  if (a === 127) return true
  if (a === 10) return true
  if (a === 192 && b === 168) return true
  if (a === 172 && b >= 16 && b <= 31) return true
  return false
}

/**
 * Allows only private LAN / loopback targets (RFC1918 + loopback + valid *.local)
 * so the local bridge can never be abused as an open SSRF proxy.
 */
export function isAllowedLanHost(rawHost) {
  if (typeof rawHost !== 'string') return false
  const host = rawHost.trim().toLowerCase()
  if (!host || host.length > 120) return false
  if (host === 'localhost' || host === '::1') return true
  if (host.endsWith('.local')) return MDNS_LOCAL_RE.test(host)
  return isPrivateLanIpv4(host)
}

/**
 * Resolves a validated LAN target to a concrete private/loopback IP address
 * so callers connect directly to the validated IP (preventing DNS rebinding
 * and OS-specific octal IPv4 parsing quirks).
 */
export async function resolveAllowedLanTarget(rawHost) {
  if (!isAllowedLanHost(rawHost)) {
    throw Object.assign(
      new Error('Хост заборонено: міст працює лише з локальними адресами (192.168.x.x, 10.x.x.x, 172.16–31.x.x, 127.0.0.1).'),
      { code: 'HOST_NOT_ALLOWED', statusCode: 400 },
    )
  }
  const host = rawHost.trim().toLowerCase()
  if (net.isIPv4(host)) {
    return { host, address: host, family: 4 }
  }
  if (host === '::1') {
    return { host, address: '::1', family: 6 }
  }
  if (host === 'localhost') {
    return { host, address: '127.0.0.1', family: 4 }
  }

  let records
  try {
    records = await dns.lookup(host, { all: true, verbatim: true })
  } catch {
    throw Object.assign(
      new Error(`Не вдалося визначити локальну адресу для «${host}».`),
      { code: 'DNS_LOOKUP_FAILED', statusCode: 502 },
    )
  }

  const valid = records.filter((rec) =>
    (rec.family === 4 && isPrivateLanIpv4(rec.address)) || (rec.family === 6 && rec.address === '::1'),
  )
  if (!valid.length || valid.length !== records.length) {
    throw Object.assign(
      new Error(`Адреса «${host}» вказує поза межі локальної мережі та заблокована.`),
      { code: 'HOST_NOT_ALLOWED', statusCode: 400 },
    )
  }
  const preferred = valid.find((r) => r.family === 4) ?? valid[0]
  return { host, address: preferred.address, family: preferred.family }
}

export function validatePort(port) {
  const num = Number(port)
  return Number.isInteger(num) && num >= 1 && num <= 65535 ? num : null
}

export function validateDeviceId(deviceId) {
  if (deviceId == null || deviceId === '') return null
  const trimmed = String(deviceId).trim()
  if (!trimmed) return null
  if (!DEVICE_ID_RE.test(trimmed) || trimmed === '.' || trimmed === '..' || trimmed.includes('..')) {
    throw Object.assign(new Error('Некоректний ідентифікатор пристрою (deviceId).'), {
      code: 'VALIDATION_ERROR',
      statusCode: 400,
    })
  }
  return trimmed
}

export function toKopecks(amountUah) {
  const num = Number(amountUah)
  if (!Number.isFinite(num) || num <= 0 || num > MAX_AMOUNT_UAH) return null
  const kopecks = Math.round(num * 100)
  return kopecks > 0 ? kopecks : null
}

/**
 * PayLink occasionally wraps JSON responses in a JSON string (double-encoded).
 */
export function parsePayLinkJson(rawText) {
  const trimmed = (rawText ?? '').trim()
  if (!trimmed) return null
  let parsed = JSON.parse(trimmed)
  if (typeof parsed === 'string') {
    parsed = JSON.parse(parsed)
  }
  return parsed
}

/**
 * Per-terminal mutex to guarantee sequential operations on a single physical terminal.
 */
export class TerminalMutex {
  #active = new Map()

  isBusy(key) {
    return this.#active.has(key)
  }

  busyKeys() {
    return Array.from(this.#active.keys())
  }

  async runExclusive(key, task) {
    if (this.#active.has(key)) {
      const err = new Error('Термінал уже виконує іншу операцію. Завершіть або скасуйте її перед новим запитом.')
      err.code = 'TERMINAL_BUSY'
      err.statusCode = 409
      throw err
    }
    const token = Symbol(key)
    this.#active.set(key, token)
    try {
      return await task()
    } finally {
      if (this.#active.get(key) === token) {
        this.#active.delete(key)
      }
    }
  }
}

async function httpJsonRequest({ host, port, method, path, body, timeoutMs = 15000, signal, maxBytes = MAX_RESPONSE_BYTES }) {
  const resolved = await resolveAllowedLanTarget(host)
  return new Promise((resolve, reject) => {
    const payload = body !== undefined ? JSON.stringify(body) : null
    const hostHeader = resolved.family === 6 ? `[${resolved.host}]:${port}` : `${resolved.host}:${port}`
    let settled = false

    const finish = (err, result) => {
      if (settled) return
      settled = true
      if (signal) signal.removeEventListener('abort', onAbort)
      if (err) reject(err)
      else resolve(result)
    }

    const req = http.request(
      {
        host: resolved.address,
        family: resolved.family,
        port,
        method,
        path,
        headers: {
          Host: hostHeader,
          Accept: 'application/json',
          ...(payload !== null
            ? {
                'Content-Type': 'application/json',
                'Content-Length': Buffer.byteLength(payload),
              }
            : {}),
        },
        timeout: timeoutMs,
      },
      (res) => {
        const chunks = []
        let total = 0
        res.on('data', (chunk) => {
          total += chunk.length
          if (total > maxBytes) {
            const err = Object.assign(new Error('Відповідь термінала перевищила допустимий розмір.'), {
              code: 'RESPONSE_TOO_LARGE',
              statusCode: 502,
            })
            req.destroy(err)
            finish(err)
            return
          }
          chunks.push(chunk)
        })
        res.on('end', () => {
          if (settled) return
          const text = Buffer.concat(chunks).toString('utf8')
          let data = null
          try {
            data = parsePayLinkJson(text)
          } catch {
            data = null
          }
          finish(null, { status: res.statusCode ?? 0, data })
        })
        res.on('error', (err) => finish(err))
      },
    )

    const onAbort = () => {
      const err = Object.assign(new Error('Операцію на терміналі скасовано касиром.'), { code: 'ABORTED', statusCode: 499 })
      req.destroy(err)
      finish(err)
    }
    if (signal) {
      if (signal.aborted) {
        onAbort()
        return
      }
      signal.addEventListener('abort', onAbort, { once: true })
    }

    req.on('timeout', () => {
      const err = Object.assign(
        new Error(`Термінал ${host}:${port} не відповів вчасно (${Math.round(timeoutMs / 1000)} с).`),
        { code: 'TIMEOUT', statusCode: 504 },
      )
      req.destroy(err)
      finish(err)
    })
    req.on('error', (err) => finish(err))

    if (payload !== null) req.write(payload)
    req.end()
  })
}

function normalizePayLinkReceipt(result, amountUah) {
  const r = result && typeof result === 'object' ? result : {}
  return {
    approved: true,
    amountUah: Math.round(amountUah * 100) / 100,
    terminalId: String(r.terminal ?? r.terminal_id ?? ''),
    rrn: String(r.rrn ?? ''),
    authCode: String(r.auth_code ?? r.approval_code ?? ''),
    cardMask: String(r.card_mask ?? r.pan ?? ''),
    cardName: String(r.card_name ?? ''),
    paymentSystem: String(r.payment_system ?? r.card_name ?? ''),
    receiptNo: String(r.receipt_no ?? r.invoice_number ?? ''),
    acquirer: String(r.acquirer_and_seller ?? ''),
    commission: Number(r.commission ?? 0) || 0,
  }
}

async function resolvePayLinkDeviceId({ host, port, deviceId, timeoutMs = 8000, signal }) {
  const explicit = validateDeviceId(deviceId)
  if (explicit) return explicit
  const devices = await payLinkDriver.discover({ host, port, timeoutMs, signal })
  if (!devices.length) {
    const err = new Error(`PayLink на ${host}:${port} не повернув жодного підключеного термінала.`)
    err.code = 'NO_DEVICES'
    err.statusCode = 404
    throw err
  }
  const preferred = devices.find((d) => d.connected) ?? devices[0]
  return validateDeviceId(preferred.id)
}

export const payLinkDriver = {
  async discover({ host, port, timeoutMs = 8000, signal }) {
    const res = await httpJsonRequest({
      host,
      port,
      method: 'GET',
      path: '/api/devices/',
      timeoutMs,
      signal,
    })
    if (res.status < 200 || res.status >= 300 || !Array.isArray(res.data)) {
      throw new Error(`PayLink (${host}:${port}) повернув HTTP ${res.status} при запиті /api/devices/.`)
    }
    return res.data
      .filter((d) => d && typeof d === 'object' && d.id && DEVICE_ID_RE.test(String(d.id).trim()))
      .map((d) => ({
        id: String(d.id).trim(),
        name: String(d.name ?? d.model ?? 'PayLink термінал'),
        model: d.model ? String(d.model) : null,
        protocol: d.protocol ? String(d.protocol) : null,
        type: d.type ? String(d.type) : null,
        connected: Boolean(d.connected),
      }))
  },

  async ping({ host, port, deviceId, timeoutMs = 8000, signal }) {
    const resolvedId = await resolvePayLinkDeviceId({ host, port, deviceId, timeoutMs, signal })
    const res = await httpJsonRequest({
      host,
      port,
      method: 'GET',
      path: `/api/pos/${encodeURIComponent(resolvedId)}/ping`,
      timeoutMs,
      signal,
    })
    if (res.data && typeof res.data === 'object') {
      if (res.data.error) {
        return { ok: false, deviceId: resolvedId, message: String(res.data.error) }
      }
      if (res.data.success) {
        return { ok: true, deviceId: resolvedId, message: `Термінал PayLink онлайн (${host}:${port}).` }
      }
    }
    return {
      ok: res.status >= 200 && res.status < 300,
      deviceId: resolvedId,
      message: res.status >= 200 && res.status < 300 ? `Термінал відповів (HTTP ${res.status}).` : `Помилка зв’язку (HTTP ${res.status}).`,
    }
  },

  async purchase({ host, port, deviceId, amountUah, timeoutMs = 90000, signal }) {
    const amount = toKopecks(amountUah)
    if (!amount) {
      throw Object.assign(new Error('Некоректна сума оплати.'), { code: 'VALIDATION_ERROR', statusCode: 400 })
    }
    const resolvedId = await resolvePayLinkDeviceId({ host, port, deviceId, timeoutMs: Math.min(8000, timeoutMs), signal })
    const res = await httpJsonRequest({
      host,
      port,
      method: 'POST',
      path: `/api/pos/${encodeURIComponent(resolvedId)}/purchase`,
      body: { amount },
      timeoutMs,
      signal,
    })
    const data = res.data && typeof res.data === 'object' ? res.data : {}
    if (data.success === true && !data.error) {
      return normalizePayLinkReceipt(data.result, amountUah)
    }
    const errMsg = data.error || data.message || `Термінал відхилив оплату (HTTP ${res.status}).`
    const err = new Error(String(errMsg))
    err.code = 'TERMINAL_DECLINED'
    err.statusCode = 422
    throw err
  },

  async refund({ host, port, deviceId, amountUah, rrn, timeoutMs = 90000, signal }) {
    const amount = toKopecks(amountUah)
    if (!amount) {
      throw Object.assign(new Error('Некоректна сума повернення.'), { code: 'VALIDATION_ERROR', statusCode: 400 })
    }
    const resolvedId = await resolvePayLinkDeviceId({ host, port, deviceId, timeoutMs: Math.min(8000, timeoutMs), signal })
    const res = await httpJsonRequest({
      host,
      port,
      method: 'POST',
      path: `/api/pos/${encodeURIComponent(resolvedId)}/refund`,
      body: rrn ? { amount, rrn: String(rrn).trim() } : { amount },
      timeoutMs,
      signal,
    })
    const data = res.data && typeof res.data === 'object' ? res.data : {}
    if (data.success === true && !data.error) {
      return normalizePayLinkReceipt(data.result, amountUah)
    }
    const errMsg = data.error || data.message || `Термінал відхилив повернення (HTTP ${res.status}).`
    const err = new Error(String(errMsg))
    err.code = 'TERMINAL_DECLINED'
    err.statusCode = 422
    throw err
  },
}

/**
 * PrivatBank JSON POS TCP protocol (port 2000, null-byte or newline delimited JSON frames).
 */
async function privatBankTcpCommand({ host, port, payload, timeoutMs = 90000, signal, maxBytes = MAX_RESPONSE_BYTES }) {
  const resolved = await resolveAllowedLanTarget(host)
  return new Promise((resolve, reject) => {
    const socket = net.createConnection({ host: resolved.address, family: resolved.family, port })
    let buffer = ''
    let totalBytes = 0
    let settled = false

    const finish = (err, result) => {
      if (settled) return
      settled = true
      clearTimeout(timer)
      if (signal) signal.removeEventListener('abort', onAbort)
      socket.destroy()
      if (err) reject(err)
      else resolve(result)
    }

    const timer = setTimeout(() => {
      finish(Object.assign(new Error(`Термінал ПриватБанк ${host}:${port} не відповів за ${Math.round(timeoutMs / 1000)} с.`), { code: 'TIMEOUT', statusCode: 504 }))
    }, timeoutMs)

    const onAbort = () => {
      try {
        socket.write(`${JSON.stringify({ method: 'Interrupt', step: 0 })}\0`)
      } catch {
        // ignore write failure during abort
      }
      finish(Object.assign(new Error('Операцію на терміналі скасовано касиром.'), { code: 'ABORTED', statusCode: 499 }))
    }

    if (signal) {
      if (signal.aborted) {
        onAbort()
        return
      }
      signal.addEventListener('abort', onAbort, { once: true })
    }

    socket.on('connect', () => {
      socket.write(`${JSON.stringify(payload)}\0`)
    })

    socket.on('data', (chunk) => {
      totalBytes += chunk.length
      if (totalBytes > maxBytes) {
        finish(Object.assign(new Error('Відповідь термінала перевищила допустимий розмір.'), { code: 'RESPONSE_TOO_LARGE', statusCode: 502 }))
        return
      }
      buffer += chunk.toString('utf8')
      const parts = buffer.split(/\0|\r?\n/)
      buffer = parts.pop() ?? ''
      for (const raw of parts) {
        const line = raw.trim()
        if (!line) continue
        let frame
        try {
          frame = JSON.parse(line)
        } catch {
          continue
        }
        // Ignore intermediate progress prompts like ServiceMessage
        if (frame.method === 'ServiceMessage') continue
        finish(null, frame)
        return
      }
    })

    socket.on('error', (err) => finish(err))
    socket.on('end', () => {
      const rest = buffer.trim()
      if (rest) {
        try {
          finish(null, JSON.parse(rest))
          return
        } catch {
          // fall through
        }
      }
      finish(new Error(`З’єднання з терміналом ${host}:${port} закрито без відповіді.`))
    })
  })
}

export const privatBankJsonDriver = {
  async discover() {
    return []
  },

  async ping({ host, port, timeoutMs = 8000, signal }) {
    const frame = await privatBankTcpCommand({
      host,
      port,
      payload: { method: 'PingDevice', step: 0 },
      timeoutMs,
      signal,
    })
    const ok = Boolean(frame && frame.error === false)
    return {
      ok,
      deviceId: frame?.params?.terminalId ? String(frame.params.terminalId) : null,
      message: ok
        ? `Термінал ПриватБанк JSON онлайн (${host}:${port}).`
        : String(frame?.errorDescription || 'Термінал повернув помилку перевірки.'),
    }
  },

  async purchase({ host, port, merchantId, amountUah, timeoutMs = 90000, signal }) {
    if (!toKopecks(amountUah)) {
      throw Object.assign(new Error('Некоректна сума оплати.'), { code: 'VALIDATION_ERROR', statusCode: 400 })
    }
    const frame = await privatBankTcpCommand({
      host,
      port,
      payload: {
        method: 'Purchase',
        step: 0,
        params: {
          amount: Number(amountUah).toFixed(2),
          discount: '',
          merchantId: merchantId ? String(merchantId) : '',
        },
      },
      timeoutMs,
      signal,
    })
    if (frame && frame.error === false) {
      const p = frame.params ?? {}
      return {
        approved: true,
        amountUah: Math.round(Number(amountUah) * 100) / 100,
        terminalId: String(p.terminalId ?? ''),
        rrn: String(p.rrn ?? ''),
        authCode: String(p.approvalCode ?? ''),
        cardMask: String(p.pan ?? ''),
        cardName: String(p.paymentSystem ?? ''),
        paymentSystem: String(p.paymentSystem ?? ''),
        receiptNo: String(p.invoiceNumber ?? p.receiptNumber ?? ''),
        acquirer: 'ПриватБанк',
        commission: 0,
      }
    }
    const err = new Error(String(frame?.errorDescription || 'Оплату на терміналі ПриватБанк відхилено.'))
    err.code = 'TERMINAL_DECLINED'
    err.statusCode = 422
    throw err
  },

  async refund({ host, port, merchantId, amountUah, rrn, timeoutMs = 90000, signal }) {
    if (!toKopecks(amountUah)) {
      throw Object.assign(new Error('Некоректна сума повернення.'), { code: 'VALIDATION_ERROR', statusCode: 400 })
    }
    const frame = await privatBankTcpCommand({
      host,
      port,
      payload: {
        method: 'Refund',
        step: 0,
        params: {
          amount: Number(amountUah).toFixed(2),
          discount: '',
          merchantId: merchantId ? String(merchantId) : '',
          rrn: rrn ? String(rrn).trim() : '',
        },
      },
      timeoutMs,
      signal,
    })
    if (frame && frame.error === false) {
      const p = frame.params ?? {}
      return {
        approved: true,
        amountUah: Math.round(Number(amountUah) * 100) / 100,
        terminalId: String(p.terminalId ?? ''),
        rrn: String(p.rrn ?? rrn ?? ''),
        authCode: String(p.approvalCode ?? ''),
        cardMask: String(p.pan ?? ''),
        cardName: String(p.paymentSystem ?? ''),
        paymentSystem: String(p.paymentSystem ?? ''),
        receiptNo: String(p.invoiceNumber ?? p.receiptNumber ?? ''),
        acquirer: 'ПриватБанк',
        commission: 0,
      }
    }
    const err = new Error(String(frame?.errorDescription || 'Повернення на терміналі відхилено.'))
    err.code = 'TERMINAL_DECLINED'
    err.statusCode = 422
    throw err
  },
}

export const customHttpDriver = {
  async discover() {
    return []
  },

  async ping({ host, port, timeoutMs = 8000, signal }) {
    const res = await httpJsonRequest({ host, port, method: 'GET', path: '/ping', timeoutMs, signal })
    const ok = res.status >= 200 && res.status < 300
    return { ok, deviceId: null, message: ok ? `HTTP-шлюз ${host}:${port} доступний.` : `HTTP ${res.status}` }
  },

  async purchase({ host, port, deviceId, merchantId, amountUah, timeoutMs = 90000, signal }) {
    const amount = toKopecks(amountUah)
    if (!amount) {
      throw Object.assign(new Error('Некоректна сума оплати.'), { code: 'VALIDATION_ERROR', statusCode: 400 })
    }
    const validDeviceId = validateDeviceId(deviceId)
    const res = await httpJsonRequest({
      host,
      port,
      method: 'POST',
      path: '/purchase',
      body: {
        amount,
        amountUah: Math.round(Number(amountUah) * 100) / 100,
        deviceId: validDeviceId || undefined,
        merchantId: merchantId || undefined,
      },
      timeoutMs,
      signal,
    })
    const data = res.data && typeof res.data === 'object' ? res.data : null
    if (res.status >= 200 && res.status < 300 && data && (data.approved === true || data.success === true) && !data.error) {
      return normalizePayLinkReceipt(data.result ?? data, amountUah)
    }
    const err = new Error(String(data?.error || data?.message || `Помилка HTTP ${res.status}`))
    err.code = 'TERMINAL_DECLINED'
    err.statusCode = 422
    throw err
  },

  async refund({ host, port, deviceId, merchantId, amountUah, rrn, timeoutMs = 90000, signal }) {
    const amount = toKopecks(amountUah)
    if (!amount) {
      throw Object.assign(new Error('Некоректна сума повернення.'), { code: 'VALIDATION_ERROR', statusCode: 400 })
    }
    const validDeviceId = validateDeviceId(deviceId)
    const res = await httpJsonRequest({
      host,
      port,
      method: 'POST',
      path: '/refund',
      body: {
        amount,
        amountUah: Math.round(Number(amountUah) * 100) / 100,
        rrn: rrn || undefined,
        deviceId: validDeviceId || undefined,
        merchantId: merchantId || undefined,
      },
      timeoutMs,
      signal,
    })
    const data = res.data && typeof res.data === 'object' ? res.data : null
    if (res.status >= 200 && res.status < 300 && data && (data.approved === true || data.success === true) && !data.error) {
      return normalizePayLinkReceipt(data.result ?? data, amountUah)
    }
    const err = new Error(String(data?.error || data?.message || `Помилка HTTP ${res.status}`))
    err.code = 'TERMINAL_DECLINED'
    err.statusCode = 422
    throw err
  },
}

export function getDriver(name) {
  switch (String(name || '').toLowerCase()) {
    case 'paylink':
      return payLinkDriver
    case 'privatbank_json':
      return privatBankJsonDriver
    case 'custom_http':
      return customHttpDriver
    default:
      return null
  }
}
