import { useCallback, useMemo } from 'react'
import { useSearchParams } from 'react-router-dom'
import { DEFAULT_PAGE_SIZE, normalizePageSize } from '@/shared/ui/paginator/pageSize'
import type { AuditQuery } from '@/shared/audit/auditApi'
import { ENTITY_TYPE_OPTIONS } from '@/shared/audit/auditLabels'

export const AUDIT_SORT_VALUES = ['at_desc', 'at_asc', 'action_asc', 'action_desc', 'actor_asc', 'actor_desc'] as const
export type AuditSort = (typeof AUDIT_SORT_VALUES)[number]

export type AuditState = {
  q: string
  entityType: string
  from: string
  to: string
  sort: AuditSort
  page: number
  pageSize: number
}

export type ExtendedAuditQuery = AuditQuery & {
  from?: string
  to?: string
  sort?: AuditSort
}

type ParamKey = keyof AuditState

export type AuditPatch = Partial<Record<ParamKey, string | number | null>>

const VALID_ENTITY_TYPES = new Set(ENTITY_TYPE_OPTIONS.map((option) => option.value))
const VALID_SORTS = new Set<string>(AUDIT_SORT_VALUES)
const ISO_DAY = /^\d{4}-\d{2}-\d{2}$/
const DEFAULTS: Partial<Record<ParamKey, string>> = {
  page: '1',
  pageSize: String(DEFAULT_PAGE_SIZE),
  sort: 'at_desc',
}

function validDay(raw: string | null): string {
  return raw && ISO_DAY.test(raw) ? raw : ''
}

export function readAuditState(params: URLSearchParams): AuditState {
  const rawEntityType = params.get('entityType') ?? ''
  const rawSort = params.get('sort') ?? ''
  const rawFrom = validDay(params.get('from'))
  const rawTo = validDay(params.get('to'))
  const [from, to] = rawFrom && rawTo && rawFrom > rawTo ? [rawTo, rawFrom] : [rawFrom, rawTo]

  return {
    q: params.get('q') ?? '',
    entityType: VALID_ENTITY_TYPES.has(rawEntityType) ? rawEntityType : '',
    from,
    to,
    sort: VALID_SORTS.has(rawSort) ? (rawSort as AuditSort) : 'at_desc',
    page: Math.max(Number(params.get('page')) || 1, 1),
    pageSize: normalizePageSize(params.get('pageSize') ?? DEFAULT_PAGE_SIZE),
  }
}

export function toAuditQuery(state: AuditState): ExtendedAuditQuery {
  return {
    entityType: state.entityType || undefined,
    q: state.q || undefined,
    from: state.from || undefined,
    to: state.to || undefined,
    sort: state.sort === 'at_desc' ? undefined : state.sort,
    page: state.page,
    pageSize: state.pageSize,
  }
}

export function useAuditState() {
  const [params, setParams] = useSearchParams()
  const state = useMemo(() => readAuditState(params), [params])

  const update = useCallback(
    (patch: AuditPatch) => {
      setParams(
        (current) => {
          const next = new URLSearchParams(current)
          for (const [key, raw] of Object.entries(patch) as [ParamKey, string | number | null][]) {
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
