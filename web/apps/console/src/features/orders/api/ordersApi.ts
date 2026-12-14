import type { components, paths } from '@polivalko/shared/api/schema'
import { api, apiFetch } from '@/shared/api/client'
import type { CsrfHeaders } from '@/shared/api/csrf'
import { downloadFile } from '@/shared/api/download'
import type { ApiResult } from '@/shared/api/useApiQuery'
import type { ConsoleOrder } from './orderDetailApi'

export type OrdersQuery = Omit<NonNullable<paths['/api/v1/console/orders']['get']['parameters']['query']>, 'sort'> & {
  shortage?: boolean
  sort?: string
}
export type OrderCountsQuery = NonNullable<paths['/api/v1/console/orders/counts']['get']['parameters']['query']> & {
  shortage?: boolean
}
export type OrderRow = components['schemas']['ConsoleOrderListItemDto']
export type OrderCounts = components['schemas']['ConsoleOrderCountsDto']
export type ChangeOrderStatusRequest = Omit<components['schemas']['ChangeOrderStatusRequest'], 'returnToStock'> & {
  returnToStock?: boolean
}

export function getOrders(query: OrdersQuery, signal?: AbortSignal) {
  return api.GET('/api/v1/console/orders', {
    params: { query: query as NonNullable<paths['/api/v1/console/orders']['get']['parameters']['query']> },
    signal,
  })
}

export function getOrderCounts(query: OrderCountsQuery, signal?: AbortSignal) {
  return api.GET('/api/v1/console/orders/counts', {
    params: { query: query as NonNullable<paths['/api/v1/console/orders/counts']['get']['parameters']['query']> },
    signal,
  })
}

export function changeOrderStatus(headers: CsrfHeaders, number: string, body: ChangeOrderStatusRequest) {
  return api.POST('/api/v1/console/orders/{number}/status', {
    params: { path: { number } },
    headers,
    body: { ...body, returnToStock: body.returnToStock ?? true },
  })
}

export function exportOrders(search: URLSearchParams) {
  const suffix = search.size ? `?${search}` : ''
  return downloadFile(`/api/v1/console/orders/export${suffix}`, 'polivalko-orders.csv')
}

export type ConsoleCreateOrderRequest = {
  items: { productId: string; quantity: number }[]
  customerName: string
  customerPhone: string
  customerEmail?: string | null
  delivery: {
    method: string
    settlementRef?: string | null
    warehouseRef?: string | null
    address?: { street?: string | null; house?: string | null; apartment?: string | null } | null
  }
  paymentMethod: string
  comment?: string | null
  internalNote?: string | null
  noCallback?: boolean
  invoiceRequested?: boolean
}

export async function createConsoleOrder(
  headers: CsrfHeaders,
  idempotencyKey: string,
  body: ConsoleCreateOrderRequest,
): Promise<ApiResult<ConsoleOrder>> {
  const response = await apiFetch('/api/v1/console/orders', {
    method: 'POST',
    headers: { ...headers, 'Content-Type': 'application/json', 'Idempotency-Key': idempotencyKey },
    body: JSON.stringify(body),
  })
  return response.ok
    ? { response, data: (await response.json()) as ConsoleOrder }
    : { response, error: await response.json().catch(() => undefined) }
}
