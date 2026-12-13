import { api } from '@/shared/api/client'

export function getSummary(signal: AbortSignal) {
  return api.GET('/api/v1/console/summary', { signal })
}
