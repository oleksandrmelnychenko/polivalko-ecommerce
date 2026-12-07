import { apiFetch } from './client'

export async function readBusiness<T>(op: string, params = '', signal?: AbortSignal) {
  const response = await apiFetch('/api/v1/console/business-analytics/' + op + (params ? '?' + params : ''), {
    cache: 'no-store',
    signal,
  })
  const body = await response.json().catch(() => undefined)
  return { response, data: response.ok ? (body as T) : undefined, error: response.ok ? undefined : body }
}
