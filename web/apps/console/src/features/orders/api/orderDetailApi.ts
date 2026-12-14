import type { components } from '@polivalko/shared/api/schema'
import { api, apiFetch } from '@/shared/api/client'
import type { CsrfHeaders } from '@/shared/api/csrf'
import type { ApiResult } from '@/shared/api/useApiQuery'

export type OrderItem = components['schemas']['ConsoleOrderItemDto']
export type ConsoleOrder = components['schemas']['ConsoleOrderDto']
export type OrderRefund = components['schemas']['ConsoleRefundDto']
export type OrderPayment = components['schemas']['ConsolePaymentDto']
export type OrderReceipt = components['schemas']['ReceiptDto']
export type CreateRefundRequest = Omit<components['schemas']['CreateRefundRequest'], 'cancelOrderOnSuccess'> & { returnToStock?: boolean; accountId?: string | null; cancelOrderOnSuccess?: boolean }
export type OrderManualPayment = {
  id: string
  day: string
  amount: string
  method: string
  accountId: string | null
  accountTitle: string
  organization?: string | null
  reference: string
  recordedBy: string
  createdAt: string
}
export type RecordOrderManualPaymentRequest = {
  id: string
  day: string
  amount: string
  method: string
  orgId?: string | null
  accountId?: string | null
  accountTitle?: string | null
  reference: string
}

export function getOrder(number: string) {
  return api.GET('/api/v1/console/orders/{number}', { params: { path: { number } } })
}

export async function getOrderPaymentAccounts() {
  return api.GET('/api/v1/console/orders/payment-accounts')
}

export function updateInvoiceTask(headers: CsrfHeaders, number: string, sent: boolean) {
  return api.POST('/api/v1/console/orders/{number}/invoice-task', {
    headers, params: { path: { number } }, body: { sent },
  })
}

export function createWaybill(headers: CsrfHeaders, number: string, body: components['schemas']['WaybillRequest']) {
  return api.POST('/api/v1/console/orders/{number}/waybills', { headers, params: { path: { number } }, body })
}

export function getOrderWaybills(number: string, refresh: boolean) {
  return api.GET('/api/v1/console/orders/{number}/waybills', {
    params: { path: { number }, query: refresh ? { refresh: 'true' } : undefined }, cache: 'no-store',
  })
}

export function createRefund(headers: CsrfHeaders, number: string, idempotencyKey: string, body: CreateRefundRequest) {
  return api.POST('/api/v1/console/orders/{number}/refunds', {
    params: { path: { number }, header: { 'Idempotency-Key': idempotencyKey } },
    headers,
    body: { ...body, cancelOrderOnSuccess: body.cancelOrderOnSuccess ?? false } as components['schemas']['CreateRefundRequest'],
  })
}

export function getOrderPayments(number: string) {
  return api.GET('/api/v1/console/orders/{number}/payments', { params: { path: { number } } })
}

export function getOrderReceipts(number: string) {
  return api.GET('/api/v1/console/orders/{number}/receipts', { params: { path: { number } } })
}

export function saveOrderNote(headers: CsrfHeaders, number: string, note: string, expectedNote: string) {
  const body = { note: note || null, expectedNote }
  return api.PUT('/api/v1/console/orders/{number}/note', { params: { path: { number } }, headers, body })
}

export async function getOrderManualPayments(number: string): Promise<ApiResult<OrderManualPayment[]>> {
  const response = await apiFetch(`/api/v1/console/orders/${encodeURIComponent(number)}/manual-payments`, { cache: 'no-store' })
  return response.ok
    ? { response, data: (await response.json()) as OrderManualPayment[] }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function recordOrderManualPayment(
  headers: CsrfHeaders,
  number: string,
  body: RecordOrderManualPaymentRequest,
): Promise<ApiResult<ConsoleOrder>> {
  const response = await apiFetch(`/api/v1/console/orders/${encodeURIComponent(number)}/manual-payments`, {
    method: 'POST',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
  return response.ok
    ? { response, data: (await response.json()) as ConsoleOrder }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function deleteOrderManualPayment(
  headers: CsrfHeaders,
  number: string,
  paymentId: string,
): Promise<ApiResult<ConsoleOrder>> {
  const response = await apiFetch(`/api/v1/console/orders/${encodeURIComponent(number)}/manual-payments/${encodeURIComponent(paymentId)}`, {
    method: 'DELETE',
    headers,
  })
  return response.ok
    ? { response, data: (await response.json()) as ConsoleOrder }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function updateOrderItems(
  headers: CsrfHeaders,
  number: string,
  items: { productId: string; quantity: number }[],
  reason?: string | null,
): Promise<ApiResult<ConsoleOrder>> {
  const response = await apiFetch(`/api/v1/console/orders/${encodeURIComponent(number)}/items`, {
    method: 'PUT',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify({ items, reason: reason || null }),
  })
  return response.ok
    ? { response, data: (await response.json()) as ConsoleOrder }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function allocateOrderShortage(
  headers: CsrfHeaders,
  number: string,
): Promise<ApiResult<ConsoleOrder>> {
  const response = await apiFetch(`/api/v1/console/orders/${encodeURIComponent(number)}/allocate-shortage`, {
    method: 'POST',
    headers,
  })
  return response.ok
    ? { response, data: (await response.json()) as ConsoleOrder }
    : { response, error: await response.json().catch(() => undefined) }
}
