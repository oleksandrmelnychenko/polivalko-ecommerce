import { apiFetch } from '@/shared/api/client'
import type { CsrfHeaders } from '@/shared/api/csrf'

export const FISCAL_REGISTERS_CHANGED_EVENT = 'polivalko:fiscal-registers-changed'

export type PosRegisterContext = {
  id: string
  orgId: string | null
  organization: string | null
  label: string
  isEcommerce: boolean
  activeInPos: boolean
  enabled: boolean
  hasKeys: boolean
  fiscalNumber: string | null
  cashAccountId: string | null
  cashAccountTitle: string | null
  bankAccountId: string | null
  bankAccountTitle: string | null
}

export type PosStoreOption = {
  id: string
  title: string
}

export type PosContext = {
  registers: PosRegisterContext[]
  stores: PosStoreOption[]
  defaultStoreId: string | null
  defaultStoreTitle: string | null
  defaultStockOrgId: string | null
  walkInPartnerId: string | null
  walkInPartnerTitle: string
}

export type PosLookupItem = {
  id: string
  name: string
  sku: string
  barcode: string | null
  unit: string
  price: number
  stock: number
  imageUrl: string | null
  exactMatch: boolean
}

export type PosSaleLineRequest = {
  productId: string
  quantity: number
  price: number
}

export type CreatePosSaleRequest = {
  id: string
  registerId: string | null
  storeId: string
  lines: PosSaleLineRequest[]
  cashAmount: number
  cardAmount: number
  issueFiscalReceipt: boolean
  partnerId?: string | null
  orgId?: string | null
  cashAccountId?: string | null
  bankAccountId?: string | null
  comment?: string | null
}

export type PosFiscalReceipt = {
  providerReceiptId: string
  fiscalCode: string | null
  receiptUrl: string | null
  registerLabel: string | null
  fiscalNumber: string | null
  isStub: boolean
}

export type PosSaleResult = {
  documentId: string
  number: string
  day: string
  total: number
  cashAmount: number
  cardAmount: number
  orgId: string
  organization: string
  storeId: string
  store: string
  partnerId: string
  partnerTitle: string
  registerId: string | null
  issueFiscalReceipt: boolean
  fiscalReceipt: PosFiscalReceipt | null
  fiscalError: string | null
}

export type PosShiftStatus = {
  registerId: string
  status: string
  shiftId: string | null
  openedAt: string | null
  isStub: boolean
}

type ApiResult<T> = {
  response: Response
  data?: T
  error?: unknown
}

export async function getPosContext(): Promise<ApiResult<PosContext>> {
  const response = await apiFetch('/api/v1/console/pos/context', { cache: 'no-store' })
  return response.ok
    ? { response, data: (await response.json()) as PosContext }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function lookupPosProducts(
  q: string,
  storeId: string | null,
  orgId: string | null,
  signal?: AbortSignal,
): Promise<ApiResult<PosLookupItem[]>> {
  const params = new URLSearchParams({ q })
  if (storeId) params.set('storeId', storeId)
  if (orgId) params.set('orgId', orgId)
  const response = await apiFetch(`/api/v1/console/pos/lookup?${params.toString()}`, {
    cache: 'no-store',
    signal,
  })
  return response.ok
    ? { response, data: (await response.json()) as PosLookupItem[] }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function createPosSale(
  headers: CsrfHeaders,
  body: CreatePosSaleRequest,
): Promise<ApiResult<PosSaleResult>> {
  const response = await apiFetch('/api/v1/console/pos/sales', {
    method: 'POST',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
  return response.ok
    ? { response, data: (await response.json()) as PosSaleResult }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function retryPosFiscalize(
  headers: CsrfHeaders,
  documentId: string,
): Promise<ApiResult<PosSaleResult>> {
  const response = await apiFetch(`/api/v1/console/pos/sales/${encodeURIComponent(documentId)}/fiscalize`, {
    method: 'POST',
    headers: { ...headers },
  })
  return response.ok
    ? { response, data: (await response.json()) as PosSaleResult }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function getPosShift(registerId: string): Promise<ApiResult<PosShiftStatus>> {
  const response = await apiFetch(`/api/v1/console/pos/shifts/${encodeURIComponent(registerId)}`, {
    cache: 'no-store',
  })
  return response.ok
    ? { response, data: (await response.json()) as PosShiftStatus }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function openPosShift(
  headers: CsrfHeaders,
  registerId: string,
): Promise<ApiResult<PosShiftStatus>> {
  const response = await apiFetch(`/api/v1/console/pos/shifts/${encodeURIComponent(registerId)}/open`, {
    method: 'POST',
    headers: { ...headers },
  })
  return response.ok
    ? { response, data: (await response.json()) as PosShiftStatus }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function closePosShift(
  headers: CsrfHeaders,
  registerId: string,
): Promise<ApiResult<PosShiftStatus>> {
  const response = await apiFetch(`/api/v1/console/pos/shifts/${encodeURIComponent(registerId)}/close`, {
    method: 'POST',
    headers: { ...headers },
  })
  return response.ok
    ? { response, data: (await response.json()) as PosShiftStatus }
    : { response, error: await response.json().catch(() => undefined) }
}
