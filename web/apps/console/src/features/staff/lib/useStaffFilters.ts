import { useCallback, useMemo } from 'react'
import { useSearchParams } from 'react-router-dom'
import { searchRecords, ukCompare } from '@polivalko/shared/lib/searchEngine'
import type { StaffUser } from '../api/staffApi'

export type StaffAccessFilter = '' | 'active' | 'locked'
export type StaffFilters = { q: string; role: string; access: StaffAccessFilter }
type StaffFilterKey = keyof StaffFilters

const KEYS: readonly StaffFilterKey[] = ['q', 'role', 'access']

function readFilters(params: URLSearchParams, validRoleIds?: ReadonlySet<string>): StaffFilters {
  const access = params.get('access')
  const rawRole = params.get('role') ?? ''
  const role = validRoleIds && validRoleIds.size > 0 && !validRoleIds.has(rawRole) ? '' : rawRole
  return {
    q: params.get('q') ?? '',
    role,
    access: access === 'active' || access === 'locked' ? access : '',
  }
}

export function useStaffFilters(validRoleIds?: ReadonlySet<string>) {
  const [params, setParams] = useSearchParams()
  const filters = useMemo(() => readFilters(params, validRoleIds), [params, validRoleIds])

  const update = useCallback(
    (patch: Partial<Record<StaffFilterKey, string | null>>) => {
      setParams(
        (current) => {
          const next = new URLSearchParams(current)
          for (const [key, raw] of Object.entries(patch)) {
            const value = raw?.trim() ?? ''
            if (value) next.set(key, value)
            else next.delete(key)
          }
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
        const next = new URLSearchParams(current)
        for (const key of KEYS) next.delete(key)
        return next
      },
      { replace: true },
    )
  }, [setParams])

  const filtered = Boolean(filters.q || filters.role || filters.access)
  return { filters, filtered, update, reset }
}

export function filterStaff(users: readonly StaffUser[], filters: StaffFilters): StaffUser[] {
  const base = users
    .filter((user) => !filters.role || user.roleId === filters.role)
    .filter((user) => !filters.access || (filters.access === 'locked' ? user.lockedOut : !user.lockedOut))

  const query = filters.q.trim()
  if (!query) {
    return [...base].sort((a, b) => ukCompare(a.displayName, b.displayName))
  }

  return searchRecords(base, query, {
    fields: [
      { name: 'displayName', weight: 10, value: (user) => user.displayName },
      { name: 'userName', weight: 9, isCode: true, value: (user) => user.userName || '' },
      { name: 'email', weight: 8, isCode: true, value: (user) => user.email },
      { name: 'roleName', weight: 6, value: (user) => user.roleName },
    ],
    tieBreaker: (a, b) => ukCompare(a.displayName, b.displayName),
  }).map((hit) => hit.item)
}
