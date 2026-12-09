import type { components } from '@polivalko/shared/api/schema'
import { api, apiFetch } from '@/shared/api/client'
import type { CsrfHeaders } from '@/shared/api/csrf'
import type { ApiResult } from '@/shared/api/useApiQuery'

type S = components['schemas']

export type IntegrationStatus = S['IntegrationStatusDto']
export type SyncJob = S['SyncJobDto']
export type SyncRun = S['ImportRunDto']
export type SyncRunStatus = S['SyncRunStatus']
export type SyncRunError = S['SyncError']
export type OutboxMessage = S['OutboxMessageDto']
export type NovaPoshtaStatus = S['NovaPoshtaStatusDto']

export function getIntegrationStatus() {
  return api.GET('/api/v1/console/integration/status')
}

export function runJob(headers: CsrfHeaders, job: string) {
  return api.POST('/api/v1/console/integration/jobs/{job}/run', { params: { path: { job } }, headers })
}

export function getRuns(job: string | undefined) {
  return api.GET('/api/v1/console/integration/runs', { params: { query: { job } } })
}

export function getOutbox() {
  return api.GET('/api/v1/console/integration/outbox')
}

export function retryOutbox(headers: CsrfHeaders, id: string) {
  return api.POST('/api/v1/console/integration/outbox/{id}/retry', { params: { path: { id } }, headers })
}

export function getNovaPoshta() {
  return api.GET('/api/v1/console/delivery/novaposhta')
}

export type DnTradeNightlyStockSettings = {
  revision: string | null
  enabled: boolean
  runHourKyiv: number
  hasApiKey: boolean
  storeId: string
  importNewProducts: boolean
  syncOperations: boolean
  minProductsGuard: number
  updatedAt: string | null
}

export type SaveDnTradeNightlyStockSettingsBody = {
  revision: string | null
  enabled: boolean
  runHourKyiv: number
  apiKey: string | null
  clearApiKey: boolean
  storeId: string
  importNewProducts: boolean
  syncOperations: boolean
  minProductsGuard: number
}

export async function getDnTradeNightlyStockSettings(): Promise<ApiResult<DnTradeNightlyStockSettings>> {
  const response = await apiFetch('/api/v1/console/integration/dntrade-nightly-stock', { cache: 'no-store' })
  return response.ok
    ? { response, data: (await response.json()) as DnTradeNightlyStockSettings }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function saveDnTradeNightlyStockSettings(
  headers: CsrfHeaders,
  body: SaveDnTradeNightlyStockSettingsBody,
): Promise<ApiResult<DnTradeNightlyStockSettings>> {
  const response = await apiFetch('/api/v1/console/integration/dntrade-nightly-stock', {
    method: 'PUT',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
  return response.ok
    ? { response, data: (await response.json()) as DnTradeNightlyStockSettings }
    : { response, error: await response.json().catch(() => undefined) }
}
