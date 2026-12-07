import { useCallback, useMemo } from 'react'
import { useSearchParams } from 'react-router-dom'
import type { DataTableSortingState } from '@/shared/ui/data-table/types'
import { DEFAULT_PAGE_SIZE, normalizePageSize } from '@/shared/ui/paginator/pageSize'
import { REQUEST_STATUSES, type RequestStatus } from '../api/requestsApi'

export type RequestSort = 'newest' | 'oldest' | 'name_asc' | 'name_desc'
type RequestsParam = 'q' | 'status' | 'from' | 'to' | 'sort' | 'page' | 'pageSize'

export type RequestsState = {
  q: string
  status: RequestStatus | ''
  from: string
  to: string
  sort: RequestSort
  page: number
  pageSize: number
}
export type RequestsPatch = Partial<Record<RequestsParam, string | number | null>>

const SORTS: readonly RequestSort[] = ['newest', 'oldest', 'name_asc', 'name_desc']
const DEFAULTS: Partial<Record<RequestsParam, string>> = { sort: 'newest', page: '1', pageSize: String(DEFAULT_PAGE_SIZE) }
const DATE = /^\d{4}-\d{2}-\d{2}$/

function readDate(value: string | null): string {
  return value && DATE.test(value) ? value : ''
}

export function isRequestStatus(value: string | null | undefined): value is RequestStatus {
  return Boolean(value) && REQUEST_STATUSES.includes(value as RequestStatus)
}

function readRequestsState(params: URLSearchParams): RequestsState {
  const status = params.get('status')
  const sort = params.get('sort') as RequestSort | null
  let from = readDate(params.get('from'))
  let to = readDate(params.get('to'))
  if (from && to && from > to) {
    ;[from, to] = [to, from]
  }
  return {
    q: params.get('q') ?? '',
    status: isRequestStatus(status) ? status : '',
    from,
    to,
    sort: sort && SORTS.includes(sort) ? sort : 'newest',
    page: Math.max(Number(params.get('page')) || 1, 1),
    pageSize: normalizePageSize(params.get('pageSize') ?? DEFAULT_PAGE_SIZE),
  }
}

export function sortToSorting(sort: RequestSort): DataTableSortingState {
  switch (sort) {
    case 'oldest':
      return [{ id: 'created', desc: false }]
    case 'name_asc':
      return [{ id: 'client', desc: false }]
    case 'name_desc':
      return [{ id: 'client', desc: true }]
    default:
      return [{ id: 'created', desc: true }]
  }
}

export function sortingToSort(sorting: DataTableSortingState): RequestSort {
  const first = sorting[0]
  if (!first) return 'newest'
  if (first.id === 'client') return first.desc ? 'name_desc' : 'name_asc'
  return first.desc ? 'newest' : 'oldest'
}

export function hasActiveRequestFilters(state: RequestsState): boolean {
  return Boolean(state.q.trim() || state.from || state.to)
}

export function useRequestsState() {
  const [params, setParams] = useSearchParams()
  const state = useMemo(() => readRequestsState(params), [params])

  const update = useCallback(
    (patch: RequestsPatch) => {
      setParams(
        (current) => {
          const next = new URLSearchParams(current)
          for (const [key, raw] of Object.entries(patch) as [RequestsParam, string | number | null][]) {
            const value = raw == null ? '' : String(raw).trim()
            if (!value || DEFAULTS[key] === value) next.delete(key)
            else next.set(key, value)
          }
          next.delete('id')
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
        for (const key of ['status', 'sort', 'pageSize'] as const) {
          const value = current.get(key)
          if (value) next.set(key, value)
        }
        return next
      },
      { replace: true },
    )
  }, [setParams])

  return { state, update, reset }
}
