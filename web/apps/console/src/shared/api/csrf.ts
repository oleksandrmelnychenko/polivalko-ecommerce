import { problemOf } from '@polivalko/shared/api/problem'
import { api } from './client'

let csrfToken: Promise<string> | null = null

function loadToken(): Promise<string> {
  if (csrfToken) return csrfToken
  const request = api.GET('/api/v1/console/auth/csrf', { cache: 'no-store' }).then(({ data, response }) => {
    if (!response.ok || !data?.token) {
      throw new Error('Не вдалося підтвердити безпеку запиту. Оновіть сторінку й спробуйте ще раз.')
    }
    return data.token
  })
  csrfToken = request
  void request.catch(() => {
    if (csrfToken === request) forgetCsrf()
  })
  return request
}

export async function csrfHeader(): Promise<{ 'X-CSRF-TOKEN': string }> {
  return { 'X-CSRF-TOKEN': await loadToken() }
}

export function forgetCsrf(): void {
  csrfToken = null
}

export type CsrfHeaders = Awaited<ReturnType<typeof csrfHeader>>

export async function withCsrf<R extends { error?: unknown }>(send: (headers: CsrfHeaders) => Promise<R>): Promise<R> {
  const request = loadToken()
  let result = await send({ 'X-CSRF-TOKEN': await request })
  if (problemOf(result)?.code === 'auth.csrf_invalid') {
    if (csrfToken === request) forgetCsrf()
    result = await send({ 'X-CSRF-TOKEN': await loadToken() })
  }
  return result
}
