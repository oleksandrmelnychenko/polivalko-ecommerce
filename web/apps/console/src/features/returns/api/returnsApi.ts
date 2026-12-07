import type { components, paths } from '@polivalko/shared/api/schema'
import { api } from '@/shared/api/client'

export type RefundRow = components['schemas']['ConsoleRefundRowDto']
export type RefundRowStatus = components['schemas']['RefundStatus']
export type RefundChannel = components['schemas']['RefundChannel']
export type RefundsQuery = NonNullable<paths['/api/v1/console/refunds']['get']['parameters']['query']> & {
  channel?: RefundChannel
  sort?: string
}

export const REFUND_STATUSES: readonly RefundRowStatus[] = ['pending', 'succeeded', 'failed']
export const REFUND_CHANNELS: readonly RefundChannel[] = ['card', 'offline']

export function getRefunds(query: RefundsQuery, signal?: AbortSignal) {
  return api.GET('/api/v1/console/refunds', {
    params: { query: query as NonNullable<paths['/api/v1/console/refunds']['get']['parameters']['query']> },
    signal,
  })
}
