import type { components, paths } from '@polivalko/shared/api/schema'
import { api } from '@/shared/api/client'
import type { CsrfHeaders } from '@/shared/api/csrf'

type S = components['schemas']

export type AccountStatusFilter = 'all' | 'confirmed' | 'unconfirmed' | 'locked'
export type AccountRow = S['ConsoleAccountDto']
export type AccountDetails = S['ConsoleAccountDetailsDto']
export type AccountAddress = S['CustomerAddressDto']
export type AccountOrder = S['ConsoleAccountOrderDto']
export type AccountsQuery = NonNullable<paths['/api/v1/console/accounts']['get']['parameters']['query']> & {
  sort?: string
}

export function getAccounts(query: AccountsQuery, signal?: AbortSignal) {
  return api.GET('/api/v1/console/accounts', {
    params: { query: query as NonNullable<paths['/api/v1/console/accounts']['get']['parameters']['query']> },
    signal,
  })
}

export function getAccount(id: string, signal?: AbortSignal) {
  return api.GET('/api/v1/console/accounts/{id}', { params: { path: { id } }, signal })
}

export function lockAccount(headers: CsrfHeaders, id: string, locked: boolean) {
  return api.POST('/api/v1/console/accounts/{id}/lock', { params: { path: { id } }, headers, body: { locked } })
}

export function sendPasswordReset(headers: CsrfHeaders, id: string) {
  return api.POST('/api/v1/console/accounts/{id}/password-reset', { params: { path: { id } }, headers })
}
