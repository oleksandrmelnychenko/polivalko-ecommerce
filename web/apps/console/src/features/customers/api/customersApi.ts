import type { components, paths } from '@polivalko/shared/api/schema'
import { api } from '@/shared/api/client'

export type CustomersQuery = Omit<NonNullable<paths['/api/v1/console/customers']['get']['parameters']['query']>, 'sort'> & {
  sort?: string
}
export type Customer = components['schemas']['ConsoleCustomerDto']

export function getCustomers(query: CustomersQuery, signal?: AbortSignal) {
  return api.GET('/api/v1/console/customers', {
    params: { query: query as NonNullable<paths['/api/v1/console/customers']['get']['parameters']['query']> },
    signal,
  })
}
