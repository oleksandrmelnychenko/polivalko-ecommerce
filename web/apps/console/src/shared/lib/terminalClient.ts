import type { PosTerminal, PosTerminalDriver, PosTerminalTransport } from '../api/posTerminals'

export const DEFAULT_BRIDGE_URL = 'http://127.0.0.1:17440'
const BRIDGE_TOKEN_STORAGE_KEY = 'pv_terminal_bridge_token'
const MAX_AMOUNT_UAH = 1_000_000
const MDNS_LOCAL_RE = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)*\.local$/
const DEVICE_ID_RE = /^[A-Za-z0-9._:-]{1,120}$/

export type TerminalEndpointConfig = {
  driver: PosTerminalDriver
  transport: PosTerminalTransport
  host: string
  port: number
  deviceId?: string | null
  merchantId?: string | null
  bridgeUrl?: string | null
  timeoutSeconds?: number
}

export type BridgeHealth = {
  online: boolean
  authenticated?: boolean
  authRequired?: boolean
  version?: string
  drivers?: string[]
  busyTerminals?: string[]
  message?: string
}

export type DiscoveredTerminalDevice = {
  id: string
  name: string
  model: string | null
  protocol: string | null
  connected: boolean
}

export type TerminalPingResult = {
  ok: boolean
  deviceId: string | null
  message: string
}

export type TerminalSaleReceipt = {
  approved: true
  amountUah: number
  terminalId: string
  rrn: string
  authCode: string
  cardMask: string
  cardName: string
  paymentSystem: string
  receiptNo: string
  acquirer: string
  commission: number
  replayed?: boolean
}

export function getBridgeToken(): string {
  if (typeof window === 'undefined') return ''
  try {
    return (window.localStorage.getItem(BRIDGE_TOKEN_STORAGE_KEY) ?? '').trim()
  } catch {
    return ''
  }
}

export function setBridgeToken(token: string): void {
  if (typeof window === 'undefined') return
  const trimmed = token.trim()
  try {
    if (trimmed) window.localStorage.setItem(BRIDGE_TOKEN_STORAGE_KEY, trimmed)
    else window.localStorage.removeItem(BRIDGE_TOKEN_STORAGE_KEY)
  } catch {
    // ignore storage errors in restricted browsing modes
  }
}

function bridgeHeaders(includeJsonContentType = false): Record<string, string> {
  const headers: Record<string, string> = {}
  if (includeJsonContentType) headers['Content-Type'] = 'application/json'
  const token = getBridgeToken()
  if (token) headers['X-Bridge-Token'] = token
  return headers
}

export function driverLabel(driver: PosTerminalDriver): string {
  switch (driver) {
    case 'paylink':
      return 'PayLink (Castles / Checkbox)'
    case 'privatbank_json':
      return 'ПриватБанк JSON (TCP)'
    case 'custom_http':
      return 'Універсальний HTTP-міст'
  }
}

export function defaultPortForDriver(driver: PosTerminalDriver): number {
  switch (driver) {
    case 'paylink':
      return 9020
    case 'privatbank_json':
      return 2000
    case 'custom_http':
      return 8080
  }
}

export function isValidLocalBridgeUrl(raw?: string | null): boolean {
  const trimmed = (raw ?? '').trim().replace(/\/+$/, '')
  if (!trimmed) return true
  try {
    const parsed = new URL(trimmed)
    if (parsed.protocol !== 'http:') return false
    if (parsed.username || parsed.password || parsed.search || parsed.hash) return false
    if (parsed.pathname !== '/' && parsed.pathname !== '') return false
    if (parsed.hostname !== '127.0.0.1' && parsed.hostname !== 'localhost') return false
    if (parsed.port) {
      const port = Number(parsed.port)
      if (!Number.isInteger(port) || port < 1 || port > 65535) return false
    }
    return true
  } catch {
    return false
  }
}

export function normalizeBridgeUrl(bridgeUrl?: string | null): string {
  const trimmed = (bridgeUrl ?? '').trim().replace(/\/+$/, '')
  if (!trimmed) return DEFAULT_BRIDGE_URL
  if (!isValidLocalBridgeUrl(trimmed)) {
    throw new Error('Адреса локального моста дозволена лише на http://127.0.0.1:<порт> або http://localhost:<порт>.')
  }
  const parsed = new URL(trimmed)
  return parsed.origin
}

function isAllowedDirectHost(rawHost: string): boolean {
  const host = rawHost.trim().toLowerCase()
  if (!host || host.length > 120) return false
  if (host === 'localhost') return true
  if (host.endsWith('.local')) return MDNS_LOCAL_RE.test(host)
  const parts = host.split('.')
  if (parts.length !== 4) return false
  if (parts.some((p) => !/^\d{1,3}$/.test(p) || (p.length > 1 && p.startsWith('0')))) return false
  const [a, b, c, d] = parts.map(Number)
  if ([a, b, c, d].some((n) => n < 0 || n > 255)) return false
  return a === 127 || a === 10 || (a === 192 && b === 168) || (a === 172 && b >= 16 && b <= 31)
}

function directBaseUrl(config: TerminalEndpointConfig): string {
  const host = (config.host ?? '').trim().toLowerCase()
  if (!isAllowedDirectHost(host)) {
    throw new Error('Хост термінала заборонено: дозволені лише локальні адреси (192.168.x.x, 10.x.x.x, 172.16–31.x.x, 127.0.0.1).')
  }
  if (!Number.isInteger(config.port) || config.port < 1 || config.port > 65535) {
    throw new Error('Некоректний порт термінала (1–65535).')
  }
  return `http://${host}:${config.port}`
}

function validateDeviceId(deviceId?: string | null): string {
  const trimmed = (deviceId ?? '').trim()
  if (!trimmed) return ''
  if (!DEVICE_ID_RE.test(trimmed) || trimmed === '.' || trimmed === '..' || trimmed.includes('..')) {
    throw new Error('Некоректний ідентифікатор термінала (UID).')
  }
  return trimmed
}

export function amountToKopecks(amountUah: number): number | null {
  if (!Number.isFinite(amountUah) || amountUah <= 0 || amountUah > MAX_AMOUNT_UAH) return null
  const kopecks = Math.round(amountUah * 100)
  return kopecks > 0 ? kopecks : null
}

/**
 * Picks the best enabled terminal for the currently selected FOP / register.
 */
export function resolveTerminalForOrg(terminals: readonly PosTerminal[], orgId: string | null | undefined): PosTerminal | null {
  const enabled = terminals.filter((t) => t.enabled)
  if (enabled.length === 0) return null
  if (orgId) {
    const exact = enabled.find((t) => t.orgId === orgId)
    if (exact) return exact
  }
  const unassigned = enabled.find((t) => !t.orgId)
  if (unassigned) return unassigned
  return enabled.length === 1 ? enabled[0]! : null
}

export function formatTerminalReceiptSummary(receipt: TerminalSaleReceipt): string {
  const parts: string[] = []
  if (receipt.cardMask) parts.push(receipt.cardMask)
  else if (receipt.paymentSystem) parts.push(receipt.paymentSystem)
  if (receipt.rrn) parts.push(`RRN ${receipt.rrn}`)
  if (receipt.authCode) parts.push(`код ${receipt.authCode}`)
  return parts.length > 0 ? parts.join(' · ') : 'Оплату підтверджено терміналом'
}

function parseMaybeDoubleJson(text: string): unknown {
  const trimmed = text.trim()
  if (!trimmed) return null
  const first = JSON.parse(trimmed)
  return typeof first === 'string' ? JSON.parse(first) : first
}

function bridgeHintError(): Error {
  return new Error(
    'Немає зв’язку з локальним мостом термінала на цьому комп’ютері. Перевірте, чи він запущений, або прийміть оплату вручну.',
  )
}

function bridgeAuthError(): Error {
  return new Error(
    'Локальний міст відхилив запит: введіть токен спарювання (із файлу bridge-token) у «Налаштування → Оплата й чеки → Банківські термінали».',
  )
}

export async function checkBridgeHealth(bridgeUrl?: string | null): Promise<BridgeHealth> {
  let base: string
  try {
    base = normalizeBridgeUrl(bridgeUrl)
  } catch (err) {
    return { online: false, message: err instanceof Error ? err.message : 'Некоректна адреса локального моста.' }
  }
  const controller = new AbortController()
  const timer = globalThis.setTimeout(() => controller.abort(), 3000)
  try {
    const res = await fetch(`${base}/health`, {
      method: 'GET',
      cache: 'no-store',
      headers: bridgeHeaders(false),
      signal: controller.signal,
    })
    if (!res.ok) return { online: false, message: `Помилка зв’язку з терміналом (код ${res.status})` }
    const data = (await res.json()) as {
      ok?: boolean
      authenticated?: boolean
      authRequired?: boolean
      version?: string
      drivers?: string[]
      busyTerminals?: string[]
    }
    return {
      online: Boolean(data.ok),
      authenticated: data.authRequired ? Boolean(data.authenticated) : true,
      authRequired: Boolean(data.authRequired),
      version: data.version,
      drivers: data.drivers,
      busyTerminals: data.busyTerminals,
    }
  } catch {
    return { online: false, message: 'Програма термінала не запущена на цьому комп’ютері' }
  } finally {
    globalThis.clearTimeout(timer)
  }
}

export async function discoverTerminalDevices(config: TerminalEndpointConfig): Promise<DiscoveredTerminalDevice[]> {
  if (config.transport === 'direct_http') {
    if (config.driver !== 'paylink') return []
    const baseUrl = directBaseUrl(config)
    const res = await fetch(`${baseUrl}/api/devices/`, { method: 'GET', cache: 'no-store' })
    if (!res.ok) throw new Error(`Помилка зв’язку з терміналом (код ${res.status})`)
    const data = parseMaybeDoubleJson(await res.text())
    if (!Array.isArray(data)) return []
    return data
      .filter((d): d is Record<string, unknown> => Boolean(d && typeof d === 'object' && 'id' in d))
      .map((d) => ({
        id: String(d.id),
        name: String(d.name ?? d.model ?? 'PayLink'),
        model: d.model ? String(d.model) : null,
        protocol: d.protocol ? String(d.protocol) : null,
        connected: Boolean(d.connected),
      }))
  }

  const base = normalizeBridgeUrl(config.bridgeUrl)
  let res: Response
  try {
    res = await fetch(`${base}/discover`, {
      method: 'POST',
      headers: bridgeHeaders(true),
      body: JSON.stringify({
        driver: config.driver,
        host: config.host,
        port: config.port,
        timeoutMs: 8000,
      }),
    })
  } catch {
    throw bridgeHintError()
  }
  if (res.status === 401) throw bridgeAuthError()
  const payload = (await res.json().catch(() => ({}))) as { devices?: DiscoveredTerminalDevice[]; error?: string }
  if (!res.ok) throw new Error(payload.error || `Помилка пошуку пристроїв (код ${res.status}).`)
  return payload.devices ?? []
}

export async function pingTerminal(config: TerminalEndpointConfig): Promise<TerminalPingResult> {
  if (config.transport === 'direct_http') {
    const baseUrl = directBaseUrl(config)
    if (config.driver === 'paylink') {
      let devId = validateDeviceId(config.deviceId)
      if (!devId) {
        const list = await discoverTerminalDevices(config)
        if (!list.length) throw new Error('Термінал не підключено. Перевірте кабель або зв’язок.')
        devId = validateDeviceId((list.find((d) => d.connected) ?? list[0]!).id)
      }
      const res = await fetch(`${baseUrl}/api/pos/${encodeURIComponent(devId)}/ping`, {
        method: 'GET',
        cache: 'no-store',
      })
      const data = (parseMaybeDoubleJson(await res.text()) ?? {}) as { success?: boolean; error?: string }
      if (data.error) return { ok: false, deviceId: devId, message: String(data.error) }
      return {
        ok: Boolean(data.success ?? res.ok),
        deviceId: devId,
        message: data.success ? `Термінал PayLink на зв’язку (${config.host}:${config.port}).` : `Помилка зв’язку з терміналом (код ${res.status})`,
      }
    }
    const res = await fetch(`${baseUrl}/ping`, { method: 'GET', cache: 'no-store' })
    return {
      ok: res.ok,
      deviceId: config.deviceId ?? null,
      message: res.ok ? `Шлюз ${config.host}:${config.port} доступний.` : `Помилка зв’язку з терміналом (код ${res.status})`,
    }
  }

  const base = normalizeBridgeUrl(config.bridgeUrl)
  let res: Response
  try {
    res = await fetch(`${base}/ping`, {
      method: 'POST',
      headers: bridgeHeaders(true),
      body: JSON.stringify({
        driver: config.driver,
        host: config.host,
        port: config.port,
        deviceId: config.deviceId || null,
        merchantId: config.merchantId || null,
        timeoutMs: 8000,
      }),
    })
  } catch {
    throw bridgeHintError()
  }
  if (res.status === 401) throw bridgeAuthError()
  const payload = (await res.json().catch(() => ({}))) as { ok?: boolean; deviceId?: string | null; message?: string; error?: string }
  if (!res.ok) throw new Error(payload.error || `Помилка зв’язку з терміналом (код ${res.status}).`)
  return {
    ok: Boolean(payload.ok),
    deviceId: payload.deviceId ?? config.deviceId ?? null,
    message: payload.message || (payload.ok ? 'Термінал на зв’язку.' : 'Термінал не відповідає.'),
  }
}

export async function chargeTerminal(
  config: TerminalEndpointConfig,
  amountUah: number,
  operationId: string,
  signal?: AbortSignal,
): Promise<TerminalSaleReceipt> {
  const kopecks = amountToKopecks(amountUah)
  if (!kopecks) throw new Error('Сума оплати має бути більшою за 0 та не перевищувати 1 000 000 ₴.')

  if (config.transport === 'direct_http') {
    const baseUrl = directBaseUrl(config)
    if (config.driver === 'paylink') {
      let devId = validateDeviceId(config.deviceId)
      if (!devId) {
        const list = await discoverTerminalDevices(config)
        if (!list.length) throw new Error('Термінал не підключено. Перевірте кабель або зв’язок.')
        devId = validateDeviceId((list.find((d) => d.connected) ?? list[0]!).id)
      }
      const res = await fetch(`${baseUrl}/api/pos/${encodeURIComponent(devId)}/purchase`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ amount: kopecks }),
        signal,
      })
      const payload = (parseMaybeDoubleJson(await res.text()) ?? {}) as {
        success?: boolean
        error?: string
        result?: Record<string, unknown>
      }
      if (payload.success !== true || payload.error) {
        throw new Error(payload.error || 'Термінал відхилив оплату. Спробуйте ще раз або прийміть оплату вручну.')
      }
      const r = payload.result ?? {}
      return {
        approved: true,
        amountUah: Math.round(amountUah * 100) / 100,
        terminalId: String(r.terminal ?? ''),
        rrn: String(r.rrn ?? ''),
        authCode: String(r.auth_code ?? ''),
        cardMask: String(r.card_mask ?? ''),
        cardName: String(r.card_name ?? ''),
        paymentSystem: String(r.payment_system ?? r.card_name ?? ''),
        receiptNo: String(r.receipt_no ?? ''),
        acquirer: String(r.acquirer_and_seller ?? ''),
        commission: Number(r.commission ?? 0) || 0,
      }
    }

    const res = await fetch(`${baseUrl}/purchase`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        amount: kopecks,
        amountUah: Math.round(amountUah * 100) / 100,
        deviceId: config.deviceId || undefined,
        merchantId: config.merchantId || undefined,
      }),
      signal,
    })
    const payload = (await res.json().catch(() => ({}))) as Record<string, unknown>
    if (!res.ok || (payload.approved !== true && payload.success !== true) || payload.error) {
      throw new Error(String(payload.error || payload.message || 'Помилка термінала. Спробуйте ще раз або прийміть оплату вручну.'))
    }
    const r = (payload.result && typeof payload.result === 'object' ? payload.result : payload) as Record<string, unknown>
    return {
      approved: true,
      amountUah: Math.round(amountUah * 100) / 100,
      terminalId: String(r.terminalId ?? r.terminal ?? ''),
      rrn: String(r.rrn ?? ''),
      authCode: String(r.authCode ?? r.auth_code ?? ''),
      cardMask: String(r.cardMask ?? r.card_mask ?? ''),
      cardName: String(r.cardName ?? r.card_name ?? ''),
      paymentSystem: String(r.paymentSystem ?? r.payment_system ?? ''),
      receiptNo: String(r.receiptNo ?? r.receipt_no ?? ''),
      acquirer: String(r.acquirer ?? ''),
      commission: Number(r.commission ?? 0) || 0,
    }
  }

  const base = normalizeBridgeUrl(config.bridgeUrl)
  let res: Response
  try {
    res = await fetch(`${base}/purchase`, {
      method: 'POST',
      headers: bridgeHeaders(true),
      body: JSON.stringify({
        driver: config.driver,
        host: config.host,
        port: config.port,
        deviceId: config.deviceId || null,
        merchantId: config.merchantId || null,
        amountUah: Math.round(amountUah * 100) / 100,
        operationId,
        timeoutMs: (config.timeoutSeconds ?? 90) * 1000,
      }),
      signal,
    })
  } catch (err) {
    if (err instanceof DOMException && err.name === 'AbortError') {
      throw new Error('Операцію на терміналі скасовано касиром.')
    }
    throw bridgeHintError()
  }

  if (res.status === 401) throw bridgeAuthError()
  const payload = (await res.json().catch(() => ({}))) as Partial<TerminalSaleReceipt> & { error?: string }
  if (!res.ok || payload.approved !== true) {
    throw new Error(payload.error || 'Термінал відхилив оплату. Спробуйте ще раз або прийміть оплату вручну.')
  }
  return payload as TerminalSaleReceipt
}

export async function abortTerminalOperation(config: TerminalEndpointConfig, operationId: string): Promise<void> {
  if (config.transport !== 'local_bridge') return
  let base: string
  try {
    base = normalizeBridgeUrl(config.bridgeUrl)
  } catch {
    return
  }
  await fetch(`${base}/abort`, {
    method: 'POST',
    headers: bridgeHeaders(true),
    body: JSON.stringify({ operationId }),
  }).catch(() => undefined)
}
