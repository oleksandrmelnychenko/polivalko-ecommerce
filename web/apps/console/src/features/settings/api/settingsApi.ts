import type { components } from '@polivalko/shared/api/schema'
import { api, apiFetch } from '@/shared/api/client'
import type { CsrfHeaders } from '@/shared/api/csrf'
import type { ApiResult } from '@/shared/api/useApiQuery'

type S = components['schemas']

export type Contacts = S['ContactsDto']
export type PickupPoint = S['ConsolePickupPointDto']
export type UpdatePickupPointRequest = S['UpdatePickupPointRequest']
export type ShopSettings = S['ShopSettingsDto']
export type Seller = S['ShopSellerDto']
export type SpecialDay = S['ShopSpecialDayDto']
export type DeliverySettings = S['DeliverySettingsDto']
export type PaymentSettings = S['PaymentSettingsDto']
export type NotificationSettings = S['NotificationSettingsDto']
export type NotificationEvents = S['NotificationEventsDto']
export type SaveNotificationSettingsRequest = S['SaveNotificationSettingsRequest']

export function getContacts() {
  return api.GET('/api/v1/console/content/contacts')
}

export function saveContacts(headers: CsrfHeaders, body: Contacts) {
  return api.PUT('/api/v1/console/content/contacts', { headers, body })
}

export function getShopSettings() {
  return api.GET('/api/v1/console/settings/shop')
}

export function saveShopSettings(headers: CsrfHeaders, body: ShopSettings) {
  return api.PUT('/api/v1/console/settings/shop', { headers, body })
}

export function getDeliverySettings() {
  return api.GET('/api/v1/console/settings/delivery')
}

export function saveDeliverySettings(headers: CsrfHeaders, body: DeliverySettings) {
  return api.PUT('/api/v1/console/settings/delivery', { headers, body })
}

export function getPickupPoints() {
  return api.GET('/api/v1/console/delivery/pickup-points')
}

export function savePickupPoint(headers: CsrfHeaders, code: string, body: UpdatePickupPointRequest) {
  return api.PUT('/api/v1/console/delivery/pickup-points/{code}', { params: { path: { code } }, headers, body })
}

export function getPaymentSettings() {
  return api.GET('/api/v1/console/settings/payments')
}

export function getNotificationSettings() {
  return api.GET('/api/v1/console/settings/notifications')
}

export function saveNotificationSettings(headers: CsrfHeaders, body: SaveNotificationSettingsRequest) {
  return api.PUT('/api/v1/console/settings/notifications', { headers, body })
}

export function sendTestNotification(headers: CsrfHeaders) {
  return api.POST('/api/v1/console/settings/notifications/test', { headers })
}

export type NavkoloConnection = S['NavkoloConnectionDto']
export type NavkoloStore = S['NavkoloStoreDto']
export type NavkoloStatus = S['NavkoloStatusDto']
export function getNavkoloSettings() { return api.GET('/api/v1/console/settings/navkolo') }
export function checkNavkolo(headers: CsrfHeaders, body: S['CheckNavkoloRequest']) { return api.POST('/api/v1/console/settings/navkolo/check', { headers, body }) }
export function saveNavkoloSettings(headers: CsrfHeaders, body: S['SaveNavkoloConnectionRequest']) { return api.PUT('/api/v1/console/settings/navkolo', { headers, body }) }

export type PaymentGateways = S['PaymentGatewaysDto'] & { settlementAccountId?: string | null }
export type SavePaymentGatewaysRequest = S['SavePaymentGatewaysRequest'] & { settlementAccountId?: string | null }
export function getPaymentGateways() { return api.GET('/api/v1/console/settings/payments/gateways') }
export function checkPaymentGateway(headers: CsrfHeaders, body: S['CheckPaymentGatewayRequest']) { return api.POST('/api/v1/console/settings/payments/gateways/check', { headers, body }) }
export function savePaymentGateways(headers: CsrfHeaders, body: SavePaymentGatewaysRequest) { return api.PUT('/api/v1/console/settings/payments/gateways', { headers, body: body as S['SavePaymentGatewaysRequest'] }) }

export type BankTransferSettings = {
  enabled: boolean
  recipientName: string | null
  taxId: string | null
  iban: string | null
  bankName: string | null
  purposeTemplate: string | null
}
export async function getBankTransferSettings(): Promise<ApiResult<BankTransferSettings>> {
  const response = await apiFetch('/api/v1/console/settings/payments/bank-transfer')
  return response.ok
    ? { response, data: (await response.json()) as BankTransferSettings }
    : { response, error: await response.json().catch(() => undefined) }
}
export async function saveBankTransferSettings(headers: CsrfHeaders, body: BankTransferSettings): Promise<ApiResult<BankTransferSettings>> {
  const response = await apiFetch('/api/v1/console/settings/payments/bank-transfer', {
    method: 'PUT',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
  return response.ok
    ? { response, data: (await response.json()) as BankTransferSettings }
    : { response, error: await response.json().catch(() => undefined) }
}

export type FiscalGateway = S['FiscalGatewayDto']
export type ReceiptMoments = S['ReceiptMomentsDto'] & { bankTransfer?: string }
export function getFiscalSettings() { return api.GET('/api/v1/console/settings/fiscal') }
export function checkFiscal(headers: CsrfHeaders, body: S['CheckFiscalRequest']) { return api.POST('/api/v1/console/settings/fiscal/check', { headers, body }) }
export function saveFiscalSettings(headers: CsrfHeaders, body: Omit<S['SaveFiscalSettingsRequest'], 'issueOn'> & { issueOn: ReceiptMoments }) {
  return api.PUT('/api/v1/console/settings/fiscal', { headers, body: body as S['SaveFiscalSettingsRequest'] })
}

export type FiscalRegister = {
  id: string
  orgId: string | null
  organization: string | null
  label: string
  isEcommerce: boolean
  activeInPos: boolean
  enabled: boolean
  hasLicenseKey: boolean
  cashierLogin: string | null
  hasPassword: boolean
  verifiedAt: string | null
  fiscalNumber: string | null
}

export type FiscalRegistersResponse = {
  revision: string | null
  registers: FiscalRegister[]
  stubAvailable?: boolean
  provider?: string
}

export type SaveFiscalRegisterBody = {
  revision: string | null
  orgId: string | null
  label: string
  isEcommerce: boolean
  activeInPos: boolean
  enabled: boolean
  licenseKey: string | null
  cashierLogin: string | null
  cashierPassword: string | null
  clearKeys: boolean
}

export type CheckFiscalRegisterBody = {
  registerId: string | null
  licenseKey: string | null
  cashierLogin: string | null
  cashierPassword: string | null
}

export const FISCAL_REGISTERS_CHANGED_EVENT = 'polivalko:fiscal-registers-changed'

export function notifyFiscalRegistersChanged() {
  window.dispatchEvent(new CustomEvent(FISCAL_REGISTERS_CHANGED_EVENT))
}

export async function getFiscalRegisters(): Promise<ApiResult<FiscalRegistersResponse>> {
  const response = await apiFetch('/api/v1/console/settings/fiscal/registers', { cache: 'no-store' })
  return response.ok
    ? { response, data: (await response.json()) as FiscalRegistersResponse }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function checkFiscalRegister(headers: CsrfHeaders, body: CheckFiscalRegisterBody): Promise<ApiResult<{ fiscalNumber: string; message: string }>> {
  const response = await apiFetch('/api/v1/console/settings/fiscal/registers/check', {
    method: 'POST',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
  return response.ok
    ? { response, data: (await response.json()) as { fiscalNumber: string; message: string } }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function saveFiscalRegister(headers: CsrfHeaders, id: string, body: SaveFiscalRegisterBody): Promise<ApiResult<FiscalRegistersResponse>> {
  const response = await apiFetch(`/api/v1/console/settings/fiscal/registers/${encodeURIComponent(id)}`, {
    method: 'PUT',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
  return response.ok
    ? { response, data: (await response.json()) as FiscalRegistersResponse }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function setActivePosFiscalRegisters(
  headers: CsrfHeaders,
  body: { revision: string | null; activePosRegisterIds: string[] },
): Promise<ApiResult<FiscalRegistersResponse>> {
  const response = await apiFetch('/api/v1/console/settings/fiscal/registers/active', {
    method: 'PUT',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
  return response.ok
    ? { response, data: (await response.json()) as FiscalRegistersResponse }
    : { response, error: await response.json().catch(() => undefined) }
}

export async function deleteFiscalRegister(
  headers: CsrfHeaders,
  id: string,
  revision: string | null,
): Promise<ApiResult<FiscalRegistersResponse>> {
  const qs = revision ? `?revision=${encodeURIComponent(revision)}` : ''
  const response = await apiFetch(`/api/v1/console/settings/fiscal/registers/${encodeURIComponent(id)}${qs}`, {
    method: 'DELETE',
    headers,
  })
  return response.ok
    ? { response, data: (await response.json()) as FiscalRegistersResponse }
    : { response, error: await response.json().catch(() => undefined) }
}

export {
  getSupplierAvailabilitySettings,
  saveSupplierAvailabilitySettings,
  type CheckoutShortagePolicy,
  type SupplierAvailabilitySettings,
} from '@/shared/api/supplierAvailability'
