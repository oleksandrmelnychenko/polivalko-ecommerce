import { useEffect } from 'react'
import { apiFetch } from '@/shared/api/client'
import type { components } from '@polivalko/shared/api/schema'
import { withCsrf } from '@/shared/api/csrf'
import { invalidateApiCache, useApiQuery, type ApiResult } from '@/shared/api/useApiQuery'

export type Page<T> = { total: number; items: T[] }
type S = components['schemas']
export type Partner = S['PartnerRow'] & {
  phone?: string | null
  discountPercent?: number
}
export type MoneyAccountRow = {
  id: string
  orgId: string
  organization: string
  title: string
  kind: string
  currency: string
  iban: string | null
  openingBalance: string
  openingDay: string
  balance: string
  isArchived: boolean
  transactionCount: number
}

export async function read<T>(path: string, init?: RequestInit): Promise<ApiResult<T>> {
  const response = await apiFetch('/api/v1/console/accounting/' + path, init)
  return response.ok
    ? { response, data: (await response.json()) as T }
    : { response, error: await response.json().catch(() => undefined) }
}
export const ACCOUNTING_DOCUMENT_CHANGED = 'accounting-document-changed'

const STATIC_REGISTER_PATHS = new Set(['references', 'organizations/requisites'])

export function useRegister<T>(
  path: string,
  enabled = true,
  options?: { keepPrevious?: boolean; staleTime?: number; reloadOnDocumentChange?: boolean },
) {
  const isStaticRef = STATIC_REGISTER_PATHS.has(path)
  const staleTime = options?.staleTime ?? (isStaticRef ? 180_000 : 0)
  const reloadOnChange = options?.reloadOnDocumentChange ?? (!isStaticRef && !path.startsWith('documents/'))
  const query = useApiQuery<T>('accounting:' + path, (signal) => read<T>(path, { signal }), {
    enabled,
    keepPrevious: options?.keepPrevious ?? true,
    staleTime,
  })
  const { reload } = query
  useEffect(() => {
    if (!enabled || !reloadOnChange) return
    window.addEventListener(ACCOUNTING_DOCUMENT_CHANGED, reload)
    return () => window.removeEventListener(ACCOUNTING_DOCUMENT_CHANGED, reload)
  }, [enabled, reload, reloadOnChange])
  return query
}
export async function save<T = string>(path: string, body?: unknown, method: 'POST' | 'PUT' | 'DELETE' = 'POST') {
  const result = await withCsrf((headers) =>
    read<T>(path, {
      method,
      headers: body !== undefined ? { ...headers, 'Content-Type': 'application/json' } : headers,
      body: body !== undefined ? JSON.stringify(body) : undefined,
    }),
  )
  if (result.response.ok) {
    if (path.startsWith('organizations') || path.startsWith('references')) {
      invalidateApiCache('accounting:references')
      invalidateApiCache('accounting:organizations/requisites')
    }
  }
  return result
}

export function remove<T = string>(path: string) {
  return save<T>(path, undefined, 'DELETE')
}

export function uploadForm<T>(path: string, formData: FormData) {
  return withCsrf((headers) =>
    read<T>(path, {
      method: 'POST',
      headers,
      body: formData,
    }),
  )
}
