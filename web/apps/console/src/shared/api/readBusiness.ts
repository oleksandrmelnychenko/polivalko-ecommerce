import { apiFetch } from './client'

function isLocalhost(): boolean {
  if (typeof window === 'undefined') return false
  const host = window.location.hostname
  return host === 'localhost' || host === '127.0.0.1' || host.endsWith('.localhost')
}

export async function readBusiness<T>(op: string, params = '', signal?: AbortSignal) {
  const response = await apiFetch('/api/v1/console/business-analytics/' + op + (params ? '?' + params : ''), {
    cache: 'no-store',
    signal,
  })
  if (!response.ok && response.status === 503 && isLocalhost()) {
    const { buildLocalYoyMock } = await import('@/features/product-analytics/api/yoyMockData')
    const mock = buildLocalYoyMock(op, params)
    if (mock !== undefined) {
      return {
        response: new Response(JSON.stringify(mock), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
        data: mock as T,
        error: undefined,
      }
    }
  }
  const body = await response.json().catch(() => undefined)
  return { response, data: response.ok ? (body as T) : undefined, error: response.ok ? undefined : body }
}
