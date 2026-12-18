import type { components } from '@polivalko/shared/api/schema'
import { apiFetch, parseJsonResult, type JsonApiResult } from '@/shared/api/client'
import type { CsrfHeaders } from '@/shared/api/csrf'

type S = components['schemas']

export const FISCAL_REGISTERS_CHANGED_EVENT = 'polivalko:fiscal-registers-changed'

export type PosRegisterContext = S['PosRegisterContextDto']
export type PosStoreOption = S['PosStoreOptionDto']
export type PosFiscalReceipt = S['PosFiscalReceiptDto']
export type PosReturnLine = S['PosReturnLineDto']
export type PosRecentSaleLine = S['PosRecentSaleLineDto']
export type PosRecentReturn = S['PosRecentReturnDto']
export type PosRecentSale = S['PosRecentSaleDto']
export type PosContext = S['PosContextDto']
export type PosLookupItem = S['PosLookupItemDto']
export type PosCategory = S['PosCategoryDto']
export type PosCatalogPage = S['PosCatalogPageDto']
export type PosSaleLineRequest = S['PosSaleLineRequest']

export type CreatePosSaleRequest = {
  id: string
  registerId: string | null
  storeId: string
  lines: PosSaleLineRequest[]
  cashAmount: number
  cardAmount: number
  debtAmount?: number
  giftCertificateCode?: string | null
  giftCertificateAmount?: number
  shiftId?: string | null
  issueFiscalReceipt: boolean
  partnerId?: string | null
  orgId?: string | null
  cashAccountId?: string | null
  bankAccountId?: string | null
  comment?: string | null
  discountPercent?: number
  orderNumber?: string | null
}

export type PosSaleResult = Required<S['PosSaleResultDto']>
export type PosReturnLineRequest = S['PosReturnLineRequest']

export type CreatePosReturnRequest = {
  id: string
  lines: PosReturnLineRequest[]
  cashAmount: number
  cardAmount: number
  debtOffsetAmount?: number
  issueFiscalReceipt: boolean
  reason?: string | null
}

export type PosReturnResult = S['PosReturnResultDto']
export type PosShiftStatus = S['PosShiftStatus']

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

export type PosClient = S['PosClientDto']
export type PosDebtorOrgBreakdown = S['PosDebtorOrgBreakdownDto']
export type PosDebtor = S['PosDebtorDto']
export type PosOpenDebtItem = Omit<S['PosOpenDebtItemDto'], 'itemKind'> & {
  itemKind: 'invoice' | 'opening' | 'dntrade'
}
export type PosDebtRepaymentAllocation = S['PosDebtRepaymentAllocationDto']
export type PosDebtRepayment = S['PosDebtRepaymentDto']
export type PosPartnerDebtDetail = Omit<S['PosPartnerDebtDetailDto'], 'openItems'> & {
  openItems: PosOpenDebtItem[]
}
export type PosClientReminder = Omit<S['PosClientReminderDto'], 'status'> & {
  status: 'pending' | 'done' | 'cancelled'
}
export type PosRemindersSummary = Omit<S['PosRemindersSummaryDto'], 'items'> & {
  items: PosClientReminder[]
}
export type PosCashOperation = Omit<S['PosCashOperationDto'], 'kind'> & {
  kind: 'cash_in' | 'cash_out'
}
export type PosXReport = Omit<S['PosXReportDto'], 'cashOperations'> & {
  cashOperations: PosCashOperation[]
}
export type PosStoreShift = Omit<S['PosStoreShiftDto'], 'status' | 'closingReport'> & {
  status: 'open' | 'closed'
  closingReport: PosXReport | null
}
export type PosCounterpartyAccount = S['PosCounterpartyAccountDto']
export type PosStoreShiftState = Omit<S['PosStoreShiftStateDto'], 'currentShift' | 'liveReport' | 'recentClosedShifts'> & {
  currentShift: PosStoreShift | null
  liveReport: PosXReport | null
  recentClosedShifts: PosStoreShift[]
}
export type PosSalesSearchPage = S['PosSalesSearchPageDto']
export type PosGiftCertificate = Omit<S['PosGiftCertificateDto'], 'status'> & {
  status: 'active' | 'redeemed' | 'cancelled' | 'expired'
}
export type PosGiftCertificateLookup = Omit<S['PosGiftCertificateLookupDto'], 'certificate'> & {
  certificate: PosGiftCertificate
}
export type PosGiftCertificatesPage = Omit<S['PosGiftCertificatesPageDto'], 'items'> & {
  items: PosGiftCertificate[]
}

type ApiResult<T> = JsonApiResult<T>
const parseResult = parseJsonResult

export async function getPosContext(): Promise<ApiResult<PosContext>> {
  return parseResult(await apiFetch('/api/v1/console/pos/context', { cache: 'no-store' }))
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
  return parseResult(await apiFetch(`/api/v1/console/pos/lookup?${params.toString()}`, { cache: 'no-store', signal }))
}

export async function getPosCategories(signal?: AbortSignal): Promise<ApiResult<PosCategory[]>> {
  return parseResult(await apiFetch('/api/v1/console/pos/categories', { cache: 'no-store', signal }))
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
  return parseResult(await apiFetch(`/api/v1/console/pos/catalog${qs ? `?${qs}` : ''}`, { cache: 'no-store', signal }))
}

export async function createPosSale(
  headers: CsrfHeaders,
  body: CreatePosSaleRequest,
): Promise<ApiResult<PosSaleResult>> {
  return parseResult(
    await apiFetch('/api/v1/console/pos/sales', {
      method: 'POST',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function searchPosSales(
  paramsInput: {
    q?: string
    from?: string
    to?: string
    filter?: string
    page?: number
    pageSize?: number
  },
  signal?: AbortSignal,
): Promise<ApiResult<PosSalesSearchPage>> {
  const params = new URLSearchParams()
  if (paramsInput.q?.trim()) params.set('q', paramsInput.q.trim())
  if (paramsInput.from) params.set('from', paramsInput.from)
  if (paramsInput.to) params.set('to', paramsInput.to)
  if (paramsInput.filter && paramsInput.filter !== 'all') params.set('filter', paramsInput.filter)
  if (paramsInput.page && paramsInput.page > 1) params.set('page', String(paramsInput.page))
  if (paramsInput.pageSize) params.set('pageSize', String(paramsInput.pageSize))
  const qs = params.toString()
  return parseResult(await apiFetch(`/api/v1/console/pos/sales${qs ? `?${qs}` : ''}`, { cache: 'no-store', signal }))
}

export async function retryPosFiscalize(headers: CsrfHeaders, documentId: string): Promise<ApiResult<PosSaleResult>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/sales/${encodeURIComponent(documentId)}/fiscalize`, {
      method: 'POST',
      headers: { ...headers },
    }),
  )
}

export async function createPosReturn(
  headers: CsrfHeaders,
  saleDocumentId: string,
  body: CreatePosReturnRequest,
): Promise<ApiResult<PosReturnResult>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/sales/${encodeURIComponent(saleDocumentId)}/return`, {
      method: 'POST',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function retryPosReturnFiscalize(headers: CsrfHeaders, returnDocumentId: string): Promise<ApiResult<PosReturnResult>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/returns/${encodeURIComponent(returnDocumentId)}/fiscalize`, {
      method: 'POST',
      headers: { ...headers },
    }),
  )
}

export async function getPosPickupOrder(orderNumber: string, signal?: AbortSignal): Promise<ApiResult<PosPickupOrder>> {
  return parseResult(await apiFetch(`/api/v1/console/orders/${encodeURIComponent(orderNumber)}`, { cache: 'no-store', signal }))
}

export async function getPosShift(registerId: string, signal?: AbortSignal): Promise<ApiResult<PosShiftStatus>> {
  return parseResult(await apiFetch(`/api/v1/console/pos/shifts/${encodeURIComponent(registerId)}`, { cache: 'no-store', signal }))
}

export async function openPosShift(headers: CsrfHeaders, registerId: string): Promise<ApiResult<PosShiftStatus>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/shifts/${encodeURIComponent(registerId)}/open`, {
      method: 'POST',
      headers: { ...headers },
    }),
  )
}

export async function closePosShift(headers: CsrfHeaders, registerId: string): Promise<ApiResult<PosShiftStatus>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/shifts/${encodeURIComponent(registerId)}/close`, {
      method: 'POST',
      headers: { ...headers },
    }),
  )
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
  return parseResult(
    await apiFetch(`/api/v1/console/pos/products/${encodeURIComponent(productId)}/barcode`, {
      method: 'POST',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify({ barcode }),
    }),
  )
}

// --- Clients & Debt Repayment ---

export async function lookupPosClients(q: string, signal?: AbortSignal): Promise<ApiResult<PosClient[]>> {
  const params = new URLSearchParams()
  if (q.trim()) params.set('q', q.trim())
  const qs = params.toString()
  return parseResult(await apiFetch(`/api/v1/console/pos/clients/lookup${qs ? `?${qs}` : ''}`, { cache: 'no-store', signal }))
}

export async function createPosClient(
  headers: CsrfHeaders,
  body: { id: string; title: string; phone?: string | null; discountPercent?: number; kind?: string; note?: string | null },
): Promise<ApiResult<PosClient>> {
  return parseResult(
    await apiFetch('/api/v1/console/pos/clients', {
      method: 'POST',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function updatePosClient(
  headers: CsrfHeaders,
  id: string,
  body: { phone?: string | null; discountPercent: number; note?: string | null },
): Promise<ApiResult<PosClient>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/clients/${encodeURIComponent(id)}`, {
      method: 'PUT',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function listPosDebtors(q?: string, orgId?: string | null, signal?: AbortSignal): Promise<ApiResult<PosDebtor[]>> {
  const params = new URLSearchParams()
  if (q?.trim()) params.set('q', q.trim())
  if (orgId) params.set('orgId', orgId)
  const qs = params.toString()
  return parseResult(await apiFetch(`/api/v1/console/pos/debts${qs ? `?${qs}` : ''}`, { cache: 'no-store', signal }))
}

export async function getPosPartnerDebtDetail(partnerId: string, signal?: AbortSignal): Promise<ApiResult<PosPartnerDebtDetail>> {
  return parseResult(await apiFetch(`/api/v1/console/pos/debts/${encodeURIComponent(partnerId)}`, { cache: 'no-store', signal }))
}

export async function repayPosDebt(
  headers: CsrfHeaders,
  partnerId: string,
  body: {
    id: string
    orgId: string
    storeId?: string | null
    registerId?: string | null
    cashAmount: number
    cardAmount: number
    issueFiscalReceipt: boolean
    cashAccountId?: string | null
    bankAccountId?: string | null
    targetDocumentId?: string | null
    targetOpeningId?: string | null
    note?: string | null
  },
): Promise<ApiResult<PosDebtRepayment>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/debts/${encodeURIComponent(partnerId)}/repay`, {
      method: 'POST',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function retryPosRepaymentFiscalize(headers: CsrfHeaders, repaymentId: string): Promise<ApiResult<PosDebtRepayment>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/debts/repayments/${encodeURIComponent(repaymentId)}/fiscalize`, {
      method: 'POST',
      headers: { ...headers },
    }),
  )
}

// --- Client Treatment Reminders ---

export async function listPosReminders(
  paramsInput: { scope?: string; q?: string; partnerId?: string | null } = {},
  signal?: AbortSignal,
): Promise<ApiResult<PosRemindersSummary>> {
  const params = new URLSearchParams()
  if (paramsInput.scope) params.set('scope', paramsInput.scope)
  if (paramsInput.q?.trim()) params.set('q', paramsInput.q.trim())
  if (paramsInput.partnerId) params.set('partnerId', paramsInput.partnerId)
  const qs = params.toString()
  return parseResult(await apiFetch(`/api/v1/console/pos/reminders${qs ? `?${qs}` : ''}`, { cache: 'no-store', signal }))
}

export async function createPosReminder(
  headers: CsrfHeaders,
  body: {
    id: string
    partnerId?: string | null
    clientName: string
    phone?: string | null
    title: string
    remindOn?: string | null
    intervalDays?: number | null
    note?: string | null
    saleDocumentId?: string | null
    saleNumber?: string | null
  },
): Promise<ApiResult<PosClientReminder>> {
  return parseResult(
    await apiFetch('/api/v1/console/pos/reminders', {
      method: 'POST',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function updatePosReminder(
  headers: CsrfHeaders,
  id: string,
  body: {
    clientName: string
    phone?: string | null
    title: string
    remindOn: string
    intervalDays?: number | null
    note?: string | null
  },
): Promise<ApiResult<PosClientReminder>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/reminders/${encodeURIComponent(id)}`, {
      method: 'PUT',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function completePosReminder(
  headers: CsrfHeaders,
  id: string,
  body: { createNext?: boolean; nextIntervalDays?: number | null; nextRemindOn?: string | null } = {},
): Promise<ApiResult<{ completed: PosClientReminder; nextReminder: PosClientReminder | null }>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/reminders/${encodeURIComponent(id)}/complete`, {
      method: 'POST',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function snoozePosReminder(
  headers: CsrfHeaders,
  id: string,
  body: { addDays?: number; remindOn?: string | null },
): Promise<ApiResult<PosClientReminder>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/reminders/${encodeURIComponent(id)}/snooze`, {
      method: 'POST',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function cancelPosReminder(headers: CsrfHeaders, id: string): Promise<ApiResult<PosClientReminder>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/reminders/${encodeURIComponent(id)}/cancel`, {
      method: 'POST',
      headers: { ...headers },
    }),
  )
}

// --- Store Shift, X-Report, Cash Operations ---

export type PosShiftHistoryPage = Omit<S['PosShiftHistoryPageDto'], 'items'> & {
  items: PosStoreShift[]
}

export async function getPosShiftHistory(
  filter: {
    storeId: string
    orgId: string
    from: string
    to: string
    cashier: string
    differencesOnly: boolean
    page: number
  },
  signal: AbortSignal,
): Promise<ApiResult<PosShiftHistoryPage>> {
  const params = new URLSearchParams({ storeId: filter.storeId, page: String(filter.page) })
  if (filter.orgId) params.set('orgId', filter.orgId)
  if (filter.from) params.set('from', filter.from)
  if (filter.to) params.set('to', filter.to)
  if (filter.cashier.trim()) params.set('cashier', filter.cashier.trim())
  if (filter.differencesOnly) params.set('differencesOnly', 'true')
  return parseResult(await apiFetch(`/api/v1/console/pos/store-shift/history?${params}`, { cache: 'no-store', signal }))
}

export async function getPosStoreShift(
  orgId: string,
  storeId: string,
  registerId?: string | null,
  signal?: AbortSignal,
): Promise<ApiResult<PosStoreShiftState>> {
  const params = new URLSearchParams({ orgId, storeId })
  if (registerId) params.set('registerId', registerId)
  return parseResult(await apiFetch(`/api/v1/console/pos/store-shift?${params.toString()}`, { cache: 'no-store', signal }))
}

export async function openPosStoreShift(
  headers: CsrfHeaders,
  body: {
    id: string
    orgId: string
    storeId: string
    registerId?: string | null
    openingCash: number
    openingNote?: string | null
    openCheckboxShift?: boolean
    serviceDepositInCheckbox?: boolean
  },
): Promise<ApiResult<PosStoreShiftState>> {
  return parseResult(
    await apiFetch('/api/v1/console/pos/store-shift/open', {
      method: 'POST',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function closePosStoreShift(
  headers: CsrfHeaders,
  body: {
    shiftId: string
    closingCash: number
    closingNote?: string | null
    closeCheckboxShift?: boolean
  },
): Promise<ApiResult<PosStoreShift>> {
  return parseResult(
    await apiFetch('/api/v1/console/pos/store-shift/close', {
      method: 'POST',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function getPosXReport(
  paramsInput: {
    orgId: string
    storeId?: string | null
    registerId?: string | null
    day?: string | null
    orgIds?: string[]
    includeCheckbox?: boolean
  },
  signal?: AbortSignal,
): Promise<ApiResult<PosXReport>> {
  const params = new URLSearchParams({ orgId: paramsInput.orgId })
  if (paramsInput.storeId) params.set('storeId', paramsInput.storeId)
  if (paramsInput.registerId) params.set('registerId', paramsInput.registerId)
  if (paramsInput.day) params.set('day', paramsInput.day)
  for (const id of paramsInput.orgIds ?? []) params.append('orgIds', id)
  if (paramsInput.includeCheckbox) params.set('includeCheckbox', 'true')
  return parseResult(await apiFetch(`/api/v1/console/pos/x-report?${params.toString()}`, { cache: 'no-store', signal }))
}

export type PosOrgOption = {
  orgId: string
  title: string
}

export async function listPosOrganizations(signal?: AbortSignal): Promise<PosOrgOption[]> {
  try {
    const res = await parseResult<Array<{ orgId: string; title: string }>>(
      await apiFetch('/api/v1/console/accounting/organizations/requisites', { cache: 'no-store', signal }),
    )
    if (!Array.isArray(res.data)) return []
    return res.data
      .filter((o) => Boolean(o.orgId) && Boolean(o.title?.trim()))
      .map((o) => ({ orgId: o.orgId, title: o.title.trim() }))
  } catch {
    return []
  }
}

export async function createPosCashOperation(
  headers: CsrfHeaders,
  body: {
    id: string
    orgId: string
    storeId: string
    registerId?: string | null
    kind: 'cash_in' | 'cash_out'
    amount: number
    reason: string
    cashAccountId?: string | null
    counterpartyAccountId?: string | null
    issueFiscalReceipt?: boolean
  },
): Promise<ApiResult<PosCashOperation>> {
  return parseResult(
    await apiFetch('/api/v1/console/pos/cash-operations', {
      method: 'POST',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function retryPosCashOpFiscalize(headers: CsrfHeaders, id: string): Promise<ApiResult<PosCashOperation>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/cash-operations/${encodeURIComponent(id)}/fiscalize`, {
      method: 'POST',
      headers: { ...headers },
    }),
  )
}

// --- Gift Certificates ---

export async function listPosCertificates(
  paramsInput: { q?: string; status?: string } = {},
  signal?: AbortSignal,
): Promise<ApiResult<PosGiftCertificatesPage>> {
  const params = new URLSearchParams()
  if (paramsInput.q?.trim()) params.set('q', paramsInput.q.trim())
  if (paramsInput.status && paramsInput.status !== 'all') params.set('status', paramsInput.status)
  const qs = params.toString()
  return parseResult(await apiFetch(`/api/v1/console/pos/certificates${qs ? `?${qs}` : ''}`, { cache: 'no-store', signal }))
}

export async function lookupPosCertificate(code: string, signal?: AbortSignal): Promise<ApiResult<PosGiftCertificateLookup>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/certificates/lookup?code=${encodeURIComponent(code.trim())}`, {
      cache: 'no-store',
      signal,
    }),
  )
}

export async function sellPosCertificate(
  headers: CsrfHeaders,
  body: {
    id: string
    code?: string | null
    nominalAmount: number
    orgId: string
    storeId: string
    registerId?: string | null
    cashAmount: number
    cardAmount: number
    issueFiscalReceipt: boolean
    cashAccountId?: string | null
    bankAccountId?: string | null
    buyerPartnerId?: string | null
    buyerName?: string | null
    buyerPhone?: string | null
    recipientName?: string | null
    recipientPhone?: string | null
    expiresOn?: string | null
    note?: string | null
  },
): Promise<ApiResult<PosGiftCertificate>> {
  return parseResult(
    await apiFetch('/api/v1/console/pos/certificates', {
      method: 'POST',
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  )
}

export async function retryPosCertificateFiscalize(headers: CsrfHeaders, id: string): Promise<ApiResult<PosGiftCertificate>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/certificates/${encodeURIComponent(id)}/fiscalize`, {
      method: 'POST',
      headers: { ...headers },
    }),
  )
}

export async function cancelPosCertificate(headers: CsrfHeaders, id: string): Promise<ApiResult<PosGiftCertificate>> {
  return parseResult(
    await apiFetch(`/api/v1/console/pos/certificates/${encodeURIComponent(id)}/cancel`, {
      method: 'POST',
      headers: { ...headers },
    }),
  )
}
