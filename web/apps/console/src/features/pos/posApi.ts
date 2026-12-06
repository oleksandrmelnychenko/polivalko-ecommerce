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
  organizationTaxId: string | null
}

export type PosStoreOption = {
  id: string
  title: string
}

export type PosFiscalReceipt = {
  providerReceiptId: string
  fiscalCode: string | null
  receiptUrl: string | null
  registerLabel: string | null
  fiscalNumber: string | null
  isStub: boolean
}

export type PosReturnLine = {
  productId: string
  name: string
  sku: string
  quantity: number
  price: number
  total: number
}

export type PosRecentSaleLine = {
  productId: string
  name: string
  sku: string
  quantity: number
  returnedQuantity: number
  remainingQuantity: number
  price: number
  listPrice: number
  total: number
}

export type PosRecentReturn = {
  documentId: string
  number: string
  day: string
  createdAt: string | null
  total: number
  cashAmount: number
  cardAmount: number
  reason: string | null
  issueFiscalReceipt: boolean
  fiscalReceipt: PosFiscalReceipt | null
  fiscalError: string | null
  lines: PosReturnLine[]
}

export type PosRecentSale = {
  documentId: string
  number: string
  day: string
  createdAt: string | null
  subtotal: number
  discountPercent: number
  discountAmount: number
  total: number
  cashAmount: number
  cardAmount: number
  orgId: string
  organization: string
  organizationTaxId: string | null
  storeId: string
  store: string
  partnerTitle: string
  registerId: string | null
  issueFiscalReceipt: boolean
  orderNumber: string | null
  fiscalReceipt: PosFiscalReceipt | null
  fiscalError: string | null
  lines: PosRecentSaleLine[]
  returns: PosRecentReturn[]
}

export type PosContext = {
  registers: PosRegisterContext[]
  stores: PosStoreOption[]
  defaultStoreId: string | null
  defaultStoreTitle: string | null
  defaultStockOrgId: string | null
  walkInPartnerId: string | null
  walkInPartnerTitle: string
  recentSales: PosRecentSale[]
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

export type PosCategory = {
  id: string
  parentId: string | null
  name: string
  slug: string
  sortOrder: number
  imageUrl: string | null
  directProductCount: number
  totalProductCount: number
}

export type PosCatalogPage = {
  items: PosLookupItem[]
  total: number
  page: number
  pageSize: number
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
  discountPercent?: number
  orderNumber?: string | null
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
  subtotal: number
  discountPercent: number
  discountAmount: number
  organizationTaxId: string | null
  orderNumber: string | null
  createdAt: string | null
  lines: PosReturnLine[] | null
}

export type PosReturnLineRequest = {
  productId: string
  quantity: number
}

export type CreatePosReturnRequest = {
  id: string
  lines: PosReturnLineRequest[]
  cashAmount: number
  cardAmount: number
  issueFiscalReceipt: boolean
  reason?: string | null
}

export type PosReturnResult = {
  documentId: string
  saleDocumentId: string
  saleNumber: string
  number: string
  day: string
  total: number
  cashAmount: number
  cardAmount: number
  orgId: string
  organization: string
  organizationTaxId: string | null
  storeId: string
  store: string
  partnerId: string
  partnerTitle: string
  registerId: string | null
  issueFiscalReceipt: boolean
  reason: string | null
  createdAt: string | null
  lines: PosReturnLine[]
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

export type PosPickupOrderItem = {
  productId: string
  sku: string
  name: string
  imageUrl: string | null
  unitPrice: { value: string; currency: string }
  quantity: number
  lineTotal: { value: string; currency: string }
}

export type PosPickupOrder = {
  number: string
  status: string
  paymentMethod: string
  paymentStatus: string
  deliveryMethod: string
  pickupAddress: string | null
  customerName: string
  phone: string
  total: { value: string; currency: string }
  items: PosPickupOrderItem[]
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

export async function getPosCategories(signal?: AbortSignal): Promise<ApiResult<PosCategory[]>> {
  const response = await apiFetch('/api/v1/console/pos/categories', {
    cache: 'no-store',
    signal,
  })
  return response.ok
    ? { response, data: (await response.json()) as PosCategory[] }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function getPosCatalog(
  paramsInput: {
    categoryId?: string | null
    q?: string
    storeId?: string | null
    orgId?: string | null
    inStockOnly?: boolean
    page?: number
    pageSize?: number
  },
  signal?: AbortSignal,
): Promise<ApiResult<PosCatalogPage>> {
  const params = new URLSearchParams()
  if (paramsInput.categoryId) params.set('categoryId', paramsInput.categoryId)
  if (paramsInput.q?.trim()) params.set('q', paramsInput.q.trim())
  if (paramsInput.storeId) params.set('storeId', paramsInput.storeId)
  if (paramsInput.orgId) params.set('orgId', paramsInput.orgId)
  if (paramsInput.inStockOnly) params.set('inStockOnly', 'true')
  if (paramsInput.page && paramsInput.page > 1) params.set('page', String(paramsInput.page))
  if (paramsInput.pageSize) params.set('pageSize', String(paramsInput.pageSize))
  const qs = params.toString()
  const response = await apiFetch(`/api/v1/console/pos/catalog${qs ? `?${qs}` : ''}`, {
    cache: 'no-store',
    signal,
  })
  return response.ok
    ? { response, data: (await response.json()) as PosCatalogPage }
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

export async function createPosReturn(
  headers: CsrfHeaders,
  saleDocumentId: string,
  body: CreatePosReturnRequest,
): Promise<ApiResult<PosReturnResult>> {
  const response = await apiFetch(`/api/v1/console/pos/sales/${encodeURIComponent(saleDocumentId)}/return`, {
    method: 'POST',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
  return response.ok
    ? { response, data: (await response.json()) as PosReturnResult }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function retryPosReturnFiscalize(
  headers: CsrfHeaders,
  returnDocumentId: string,
): Promise<ApiResult<PosReturnResult>> {
  const response = await apiFetch(`/api/v1/console/pos/returns/${encodeURIComponent(returnDocumentId)}/fiscalize`, {
    method: 'POST',
    headers: { ...headers },
  })
  return response.ok
    ? { response, data: (await response.json()) as PosReturnResult }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function getPosPickupOrder(orderNumber: string, signal?: AbortSignal): Promise<ApiResult<PosPickupOrder>> {
  const response = await apiFetch(`/api/v1/console/orders/${encodeURIComponent(orderNumber)}`, {
    cache: 'no-store',
    signal,
  })
  return response.ok
    ? { response, data: (await response.json()) as PosPickupOrder }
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

export type BindPosBarcodeResult = {
  productId: string
  barcode: string
  alreadyPresent: boolean
}

export async function bindPosProductBarcode(
  headers: CsrfHeaders,
  productId: string,
  barcode: string,
): Promise<ApiResult<BindPosBarcodeResult>> {
  const response = await apiFetch(`/api/v1/console/pos/products/${encodeURIComponent(productId)}/barcode`, {
    method: 'POST',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify({ barcode }),
  })
  return response.ok
    ? { response, data: (await response.json()) as BindPosBarcodeResult }
    : { response, error: await response.json().catch(() => undefined) }
}
