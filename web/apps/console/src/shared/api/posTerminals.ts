import { apiFetch } from '@/shared/api/client'
import type { CsrfHeaders } from '@/shared/api/csrf'
import type { ApiResult } from '@/shared/api/useApiQuery'

export type PosTerminalDriver = 'paylink' | 'privatbank_json' | 'custom_http'
export type PosTerminalTransport = 'local_bridge' | 'direct_http'

export type PosTerminal = {
  id: string
  orgId: string | null
  organization: string | null
  label: string
  model: string | null
  driver: PosTerminalDriver
  transport: PosTerminalTransport
  host: string
  port: number
  deviceId: string | null
  merchantId: string | null
  bridgeUrl: string | null
  timeoutSeconds: number
  autoSendOnCard: boolean
  enabled: boolean
  updatedAt: string
}

export type PosTerminalsResponse = {
  revision: string | null
  terminals: PosTerminal[]
}

export type SavePosTerminalBody = {
  revision: string | null
  orgId: string | null
  label: string
  model: string | null
  driver: PosTerminalDriver
  transport: PosTerminalTransport
  host: string
  port: number
  deviceId: string | null
  merchantId: string | null
  bridgeUrl: string | null
  timeoutSeconds: number
  autoSendOnCard: boolean
  enabled: boolean
}

export const POS_TERMINALS_CHANGED_EVENT = 'polivalko:pos-terminals-changed'

export function notifyPosTerminalsChanged() {
  window.dispatchEvent(new CustomEvent(POS_TERMINALS_CHANGED_EVENT))
}

export async function getPosTerminals(): Promise<ApiResult<PosTerminalsResponse>> {
  const response = await apiFetch('/api/v1/console/settings/pos/terminals', { cache: 'no-store' })
  return response.ok
    ? { response, data: (await response.json()) as PosTerminalsResponse }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function savePosTerminal(
  headers: CsrfHeaders,
  id: string,
  body: SavePosTerminalBody,
): Promise<ApiResult<PosTerminalsResponse>> {
  const response = await apiFetch(`/api/v1/console/settings/pos/terminals/${encodeURIComponent(id)}`, {
    method: 'PUT',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
  return response.ok
    ? { response, data: (await response.json()) as PosTerminalsResponse }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function deletePosTerminal(
  headers: CsrfHeaders,
  id: string,
  revision: string | null,
): Promise<ApiResult<PosTerminalsResponse>> {
  const qs = revision ? `?revision=${encodeURIComponent(revision)}` : ''
  const response = await apiFetch(`/api/v1/console/settings/pos/terminals/${encodeURIComponent(id)}${qs}`, {
    method: 'DELETE',
    headers,
  })
  return response.ok
    ? { response, data: (await response.json()) as PosTerminalsResponse }
    : { response, error: await response.json().catch(() => undefined) }
}
