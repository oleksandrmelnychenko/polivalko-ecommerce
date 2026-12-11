import { useCallback, useMemo } from 'react'
import { useSearchParams } from 'react-router-dom'
import type { DataTableSortingState } from '@/shared/ui/data-table/types'
import { DEFAULT_PAGE_SIZE, normalizePageSize } from '@/shared/ui/paginator/pageSize'
import type { AccountStatusFilter, AccountsQuery } from '../api/accountsApi'

export type AccountSort = 'newest' | 'oldest' | 'name_asc' | 'name_desc' | 'email_asc' | 'email_desc'
export type AccountsParam = 'q' | 'status' | 'sort' | 'page' | 'pageSize'

export type AccountsState = {
  q: string
  status: AccountStatusFilter
  sort: AccountSort
  page: number
  pageSize: number
}

export type AccountsPatch = Partial<Record<AccountsParam, string | number | null>>

export const DEFAULT_ACCOUNT_SORT: AccountSort = 'newest'

export const accountStatusLabel: Record<AccountStatusFilter, string> = {
  all: 'Усі',
  confirmed: 'Пошта підтверджена',
  unconfirmed: 'Пошта не підтверджена',
  locked: 'Заблоковані',
}

export const accountSortLabel: Record<AccountSort, string> = {
  newest: 'Спочатку нові',
  oldest: 'Спочатку давні',
  name_asc: 'Ім’я (А → Я)',
  name_desc: 'Ім’я (Я → А)',
  email_asc: 'Ел. пошта (A → Z)',
  email_desc: 'Ел. пошта (Z → A)',
}

export const ACCOUNT_STATUS_OPTIONS = (Object.keys(accountStatusLabel) as AccountStatusFilter[]).map((value) => ({ value, label: accountStatusLabel[value] }))
export const ACCOUNT_SORT_OPTIONS = (Object.keys(accountSortLabel) as AccountSort[]).map((value) => ({ value, label: accountSortLabel[value] }))

const DEFAULTS: Partial<Record<AccountsParam, string>> = { status: 'all', sort: DEFAULT_ACCOUNT_SORT, page: '1', pageSize: String(DEFAULT_PAGE_SIZE) }

export function isAccountStatus(value: string | null | undefined): value is AccountStatusFilter {
  return typeof value === 'string' && Object.hasOwn(accountStatusLabel, value)
}

export function isAccountSort(value: string | null | undefined): value is AccountSort {
  return typeof value === 'string' && Object.hasOwn(accountSortLabel, value)
}

export function readAccountsState(params: URLSearchParams): AccountsState {
  const status = params.get('status')
  const sort = params.get('sort')
  return {
    q: params.get('q') ?? '',
    status: isAccountStatus(status) ? status : 'all',
    sort: isAccountSort(sort) ? sort : DEFAULT_ACCOUNT_SORT,
    page: Math.max(Number(params.get('page')) || 1, 1),
    pageSize: normalizePageSize(params.get('pageSize') ?? DEFAULT_PAGE_SIZE),
  }
}

export function toAccountsQuery(state: AccountsState): AccountsQuery {
  return {
    q: state.q.trim() || undefined,
    status: state.status === 'all' ? undefined : state.status,
    sort: state.sort === DEFAULT_ACCOUNT_SORT ? undefined : state.sort,
    page: state.page,
    pageSize: state.pageSize,
  }
}

export function sortToSorting(sort: AccountSort): DataTableSortingState {
  switch (sort) {
    case 'oldest':
      return [{ id: 'createdAt', desc: false }]
    case 'name_asc':
      return [{ id: 'account', desc: false }]
    case 'name_desc':
      return [{ id: 'account', desc: true }]
    case 'email_asc':
    case 'email_desc':
      return []
    case 'newest':
    default:
      return [{ id: 'createdAt', desc: true }]
  }
}

export function sortingToSort(sorting: DataTableSortingState): AccountSort {
  const first = sorting[0]
  if (!first) return DEFAULT_ACCOUNT_SORT
  if (first.id === 'account') return first.desc ? 'name_desc' : 'name_asc'
  return first.desc ? 'newest' : 'oldest'
}

export function accountHref(id: string): string {
  return `/sales/customers?tab=accounts&id=${encodeURIComponent(id)}`
}

export function useAccountsState() {
  const [params, setParams] = useSearchParams()
  const state = useMemo(() => readAccountsState(params), [params])

  const update = useCallback(
    (patch: AccountsPatch) => {
      setParams(
        (current) => {
          const next = new URLSearchParams(current)
          for (const [key, raw] of Object.entries(patch) as [AccountsParam, string | number | null][]) {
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

  return { state, update }
}
