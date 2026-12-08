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
  debtOffsetAmount?: number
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
  debtAmount: number
  currentDue?: number
  giftCertificateCode: string | null
  giftCertificateAmount: number
  shiftId: string | null
  orgId: string
  organization: string
  organizationTaxId: string | null
  storeId: string
  store: string
  partnerId: string | null
  partnerTitle: string
  partnerPhone: string | null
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

export type PosSaleResult = {
  documentId: string
  number: string
  day: string
  total: number
  cashAmount: number
  cardAmount: number
  debtAmount: number
  currentDue?: number
  giftCertificateCode: string | null
  giftCertificateAmount: number
  shiftId: string | null
  orgId: string
  organization: string
  storeId: string
  store: string
  partnerId: string
  partnerTitle: string
  partnerPhone: string | null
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
  debtOffsetAmount?: number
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
  debtOffsetAmount?: number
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
  cashBalance?: number | null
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

export type PosClient = {
  id: string
  title: string
  kind: string | null
  category: string | null
  phone: string | null
  discountPercent: number
  totalDebt: number
  openDebtCount: number
  dueRemindersCount: number
  note: string | null
}

export type PosDebtorOrgBreakdown = {
  orgId: string
  organization: string
  debt: number
}

export type PosDebtor = {
  partnerId: string
  partnerTitle: string
  phone: string | null
  discountPercent: number
  totalDebt: number
  openItemsCount: number
  oldestDay: string | null
  byOrg: PosDebtorOrgBreakdown[]
}

export type PosOpenDebtItem = {
  itemKind: 'invoice' | 'opening'
  itemId: string
  number: string
  day: string
  orgId: string
  organization: string
  total: number
  paid: number
  due: number
}

export type PosDebtRepaymentAllocation = {
  itemKind: string
  itemId: string
  number: string
  amount: number
}

export type PosDebtRepayment = {
  id: string
  number: string
  partnerId: string
  partnerTitle: string
  partnerPhone: string | null
  orgId: string
  organization: string
  organizationTaxId: string | null
  storeId: string | null
  registerId: string | null
  day: string
  totalAmount: number
  cashAmount: number
  cardAmount: number
  note: string | null
  issueFiscalReceipt: boolean
  fiscalReceipt: PosFiscalReceipt | null
  fiscalError: string | null
  createdBy: string
  createdAt: string
  allocations: PosDebtRepaymentAllocation[]
}

export type PosPartnerDebtDetail = {
  client: PosClient
  openItems: PosOpenDebtItem[]
  recentRepayments: PosDebtRepayment[]
}

export type PosClientReminder = {
  id: string
  partnerId: string | null
  clientName: string
  phone: string | null
  title: string
  note: string | null
  remindOn: string
  intervalDays: number | null
  status: 'pending' | 'done' | 'cancelled'
  saleDocumentId: string | null
  saleNumber: string | null
  createdBy: string
  createdAt: string
  completedBy: string | null
  completedAt: string | null
  daysUntil: number
}

export type PosRemindersSummary = {
  overdueCount: number
  todayCount: number
  upcomingCount: number
  totalPendingCount: number
  items: PosClientReminder[]
}

export type PosCashOperation = {
  id: string
  shiftId: string | null
  registerId: string | null
  orgId: string
  organization: string
  storeId: string
  store: string
  cashAccountId: string
  cashAccountTitle: string
  counterpartyAccountId: string | null
  counterpartyAccountTitle: string | null
  kind: 'cash_in' | 'cash_out'
  amount: number
  reason: string
  day: string
  createdAt: string
  createdBy: string
  fiscalReceiptId: string | null
  fiscalCode: string | null
  fiscalUrl: string | null
  fiscalError: string | null
}

export type PosXReport = {
  shiftId: string | null
  scopeLabel: string
  generatedAt: string
  periodFrom: string | null
  periodTo: string | null
  orgId: string
  organization: string
  organizationTaxId: string | null
  storeId: string | null
  store: string | null
  registerId: string | null
  registerLabel: string | null
  openingCash: number
  salesCount: number
  salesGross: number
  discountsTotal: number
  salesTotal: number
  salesCash: number
  salesCard: number
  salesDebt: number
  salesCertificate: number
  returnsCount: number
  returnsTotal: number
  returnsCash: number
  returnsCard: number
  debtRepaymentsCount: number
  debtRepaymentsTotal: number
  debtRepaymentsCash: number
  debtRepaymentsCard: number
  certificateSalesCount: number
  certificateSalesTotal: number
  certificateSalesCash: number
  certificateSalesCard: number
  cashInCount: number
  cashInTotal: number
  cashOutCount: number
  cashOutTotal: number
  netCashReceipts: number
  netCardReceipts: number
  expectedCashInDrawer: number
  cashOperations: PosCashOperation[]
  checkboxReportText: string | null
  checkboxReportSerial: number | null
  checkboxReportError: string | null
}

export type PosStoreShift = {
  id: string
  registerId: string | null
  registerLabel: string | null
  orgId: string
  organization: string
  storeId: string
  store: string
  cashAccountId: string | null
  bankAccountId: string | null
  status: 'open' | 'closed'
  openedAt: string
  openedBy: string
  openingCash: number
  openingNote: string | null
  closedAt: string | null
  closedBy: string | null
  expectedClosingCash: number | null
  closingCash: number | null
  cashDifference: number | null
  closingNote: string | null
  checkboxShiftId: string | null
  closingReport: PosXReport | null
}

export type PosCounterpartyAccount = {
  id: string
  title: string
  kind: string
}

export type PosStoreShiftState = {
  currentShift: PosStoreShift | null
  liveReport: PosXReport
  suggestedOpeningCash: number
  cashAccountCurrentBalance: number | null
  recentClosedShifts: PosStoreShift[]
  orgAccounts: PosCounterpartyAccount[]
}

export type PosSalesSearchPage = {
  items: PosRecentSale[]
  total: number
  page: number
  pageSize: number
}

export type PosGiftCertificate = {
  id: string
  code: string
  nominalAmount: number
  remainingAmount: number
  status: 'active' | 'redeemed' | 'cancelled' | 'expired'
  orgId: string
  organization: string
  organizationTaxId: string | null
  storeId: string
  store: string
  registerId: string | null
  buyerPartnerId: string | null
  buyerName: string | null
  buyerPhone: string | null
  recipientName: string | null
  recipientPhone: string | null
  note: string | null
  cashAmount: number
  cardAmount: number
  issuedDay: string
  expiresOn: string | null
  createdAt: string
  createdBy: string
  issueFiscalReceipt: boolean
  fiscalReceipt: PosFiscalReceipt | null
  fiscalError: string | null
}

export type PosGiftCertificateLookup = {
  certificate: PosGiftCertificate
  usable: boolean
  blockReason: string | null
}

export type PosGiftCertificatesPage = {
  activeCount: number
  activeRemainingTotal: number
  items: PosGiftCertificate[]
}

type ApiResult<T> = {
  response: Response
  data?: T
  error?: unknown
}

async function parseResult<T>(response: Response): Promise<ApiResult<T>> {
  return response.ok
    ? { response, data: (await response.json()) as T }
    : { response, error: await response.json().catch(() => undefined) }
}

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

export async function getPosShift(registerId: string): Promise<ApiResult<PosShiftStatus>> {
  return parseResult(await apiFetch(`/api/v1/console/pos/shifts/${encodeURIComponent(registerId)}`, { cache: 'no-store' }))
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
    includeCheckbox?: boolean
  },
  signal?: AbortSignal,
): Promise<ApiResult<PosXReport>> {
  const params = new URLSearchParams({ orgId: paramsInput.orgId })
  if (paramsInput.storeId) params.set('storeId', paramsInput.storeId)
  if (paramsInput.registerId) params.set('registerId', paramsInput.registerId)
  if (paramsInput.day) params.set('day', paramsInput.day)
  if (paramsInput.includeCheckbox) params.set('includeCheckbox', 'true')
  return parseResult(await apiFetch(`/api/v1/console/pos/x-report?${params.toString()}`, { cache: 'no-store', signal }))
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
