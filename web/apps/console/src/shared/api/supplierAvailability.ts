import { apiFetch } from './client'
import type { CsrfHeaders } from './csrf'
import type { ApiResult } from './useApiQuery'

export type CheckoutShortagePolicy = 'awaiting_confirmation' | 'allow_immediate_payment'

export type SupplierAvailabilitySettings = {
  enabled: boolean
  showDeliveryNoteOnShop: boolean
  defaultDeliveryNote: string
  checkoutPolicyWhenShort: CheckoutShortagePolicy
  disallowUnprofitableOffers: boolean
}

export async function getSupplierAvailabilitySettings(): Promise<ApiResult<SupplierAvailabilitySettings>> {
  const response = await apiFetch('/api/v1/console/settings/supplier-availability', { cache: 'no-store' })
  return response.ok
    ? { response, data: (await response.json()) as SupplierAvailabilitySettings }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function saveSupplierAvailabilitySettings(
  headers: CsrfHeaders,
  body: SupplierAvailabilitySettings,
): Promise<ApiResult<SupplierAvailabilitySettings>> {
  const response = await apiFetch('/api/v1/console/settings/supplier-availability', {
    method: 'PUT',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
  return response.ok
    ? { response, data: (await response.json()) as SupplierAvailabilitySettings }
    : { response, error: await response.json().catch(() => undefined) }
}
