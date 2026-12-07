import { useCallback, useMemo } from 'react'
import { useSearchParams } from 'react-router-dom'
import type { DataTableSortingState } from '@/shared/ui/data-table/types'
import { DEFAULT_PAGE_SIZE, normalizePageSize } from '@/shared/ui/paginator/pageSize'
import { REFUND_CHANNELS, REFUND_STATUSES, type RefundChannel, type RefundRowStatus, type RefundsQuery } from '../api/returnsApi'

export type RefundSort = 'newest' | 'oldest' | 'amount_desc' | 'amount_asc'
export type ReturnsParam = 'q' | 'status' | 'channel' | 'from' | 'to' | 'sort' | 'page' | 'pageSize'

export type ReturnsState = {
  q: string
  status: RefundRowStatus | ''
  channel: RefundChannel | ''
  from: string
  to: string
  sort: RefundSort
  page: number
  pageSize: number
}

export type ReturnsPatch = Partial<Record<ReturnsParam, string | number | null>>

const SORTS: readonly RefundSort[] = ['newest', 'oldest', 'amount_desc', 'amount_asc']
const DEFAULTS: Partial<Record<ReturnsParam, string>> = { sort: 'newest', page: '1', pageSize: String(DEFAULT_PAGE_SIZE) }
const DATE = /^\d{4}-\d{2}-\d{2}$/

function readDate(value: string | null): string {
  return value && DATE.test(value) ? value : ''
}

export function readReturnsState(params: URLSearchParams): ReturnsState {
  const status = params.get('status') as RefundRowStatus | null
  const channel = params.get('channel') as RefundChannel | null
  const sort = params.get('sort') as RefundSort | null
  let from = readDate(params.get('from'))
  let to = readDate(params.get('to'))
  if (from && to && from > to) {
    ;[from, to] = [to, from]
  }
  return {
    q: params.get('q') ?? '',
    status: status && REFUND_STATUSES.includes(status) ? status : '',
    channel: channel && REFUND_CHANNELS.includes(channel) ? channel : '',
    from,
    to,
    sort: sort && SORTS.includes(sort) ? sort : 'newest',
    page: Math.max(Number(params.get('page')) || 1, 1),
    pageSize: normalizePageSize(params.get('pageSize') ?? DEFAULT_PAGE_SIZE),
  }
}

export function toRefundsQuery(state: ReturnsState): RefundsQuery {
  return {
    q: state.q.trim() || undefined,
    status: state.status || undefined,
    channel: state.channel || undefined,
    from: state.from || undefined,
    to: state.to || undefined,
    sort: state.sort === 'newest' ? undefined : state.sort,
    page: state.page,
    pageSize: state.pageSize,
  }
}

export function sortToSorting(sort: RefundSort): DataTableSortingState {
  switch (sort) {
    case 'oldest':
      return [{ id: 'created', desc: false }]
    case 'amount_desc':
      return [{ id: 'amount', desc: true }]
    case 'amount_asc':
      return [{ id: 'amount', desc: false }]
    default:
      return [{ id: 'created', desc: true }]
  }
}

export function sortingToSort(sorting: DataTableSortingState): RefundSort {
  const first = sorting[0]
  if (!first) return 'newest'
  if (first.id === 'amount') return first.desc ? 'amount_desc' : 'amount_asc'
  return first.desc ? 'newest' : 'oldest'
}

export function hasActiveFilters(state: ReturnsState): boolean {
  return Boolean(state.q.trim() || state.status || state.channel || state.from || state.to)
}

export function useReturnsState() {
  const [params, setParams] = useSearchParams()
  const state = useMemo(() => readReturnsState(params), [params])

  const update = useCallback(
    (patch: ReturnsPatch) => {
      setParams(
        (current) => {
          const next = new URLSearchParams(current)
          for (const [key, raw] of Object.entries(patch) as [ReturnsParam, string | number | null][]) {
            const value = raw == null ? '' : String(raw).trim()
            if (!value || DEFAULTS[key] === value) next.delete(key)
            else next.set(key, value)
          }
          if (!('page' in patch)) next.delete('page')
          return next
        },
        { replace: true },
      )
    },
    [setParams],
  )

  const reset = useCallback(() => {
    setParams(
      (current) => {
        const next = new URLSearchParams()
        const pageSize = current.get('pageSize')
        if (pageSize) next.set('pageSize', pageSize)
        return next
      },
      { replace: true },
    )
  }, [setParams])

  return { state, update, reset }
}
