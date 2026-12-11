import type { components } from '@polivalko/shared/api/schema'
import type { Partner } from '@/shared/api/accounting'
export { read, remove, save, uploadForm, useRegister, ACCOUNTING_DOCUMENT_CHANGED, type Page, type Partner } from '@/shared/api/accounting'
type S = components['schemas']
export type Doc = S['DocumentRow']
export type Card = S['DocumentCard']
export type Balance = S['BalanceRow']
export type Report = S['BalanceReport']
export type Ref = S['RegisterReference']
export type PartnerCard = Omit<S['PartnerCard'], 'partner'> & { partner: Partner }
export function currencyLabel(currency: string | null | undefined) {
  return currency ? ({ '980': 'грн', UAH: 'грн', '840': 'USD', '978': 'EUR' }[currency] ?? currency) : ''
}

export const txKindLabels: Record<string, string> = {
  income: 'Внесення',
  expense: 'Витрата',
  transfer_in: 'Переказ (вхідний)',
  transfer_out: 'Переказ (вихідний)',
  invoice_payment: 'Оплата документа',
  order_payment: 'Оплата замовлення',
  order_refund: 'Повернення замовлення',
}

export function money(value: string | null, currency?: string | null) {
  if (value === null) return '—'
  const trimmed = value.trim()
  if (!trimmed) return '—'
  const sign = trimmed.startsWith('-') ? '−' : ''
  const unsigned = trimmed.replace(/^[+-]/, '')
  const [wholeRaw, fractionRaw = ''] = unsigned.split('.')
  const whole = (wholeRaw || '0').replace(/\B(?=(\d{3})+(?!\d))/g, ' ')
  const significant = fractionRaw.replace(/0+$/, '')
  const fraction = significant.length <= 2 ? significant.padEnd(2, '0') : significant
  return sign + whole + ',' + fraction + (currency ? ' ' + currencyLabel(currency) : '')
}

export function formatKopecks(kopecks: bigint | null) {
  if (kopecks === null) return '—'
  const sign = kopecks < 0n ? '-' : ''
  const digits = (kopecks < 0n ? -kopecks : kopecks).toString().padStart(3, '0')
  return money(sign + digits.slice(0, -2) + '.' + digits.slice(-2), 'UAH')
}

export function quantityText(value: string | null) {
  if (value === null) return '—'
  const trimmed = value.trim()
  if (!trimmed) return '—'
  const sign = trimmed.startsWith('-') ? '−' : ''
  const unsigned = trimmed.replace(/^[+-]/, '')
  const [wholeRaw, fractionRaw = ''] = unsigned.split('.')
  const whole = (wholeRaw || '0').replace(/\B(?=(\d{3})+(?!\d))/g, ' ')
  const significant = fractionRaw.replace(/0+$/, '')
  return sign + whole + (significant ? ',' + significant : '')
}

export const stockOperationNames: Record<string, string> = {
  income: 'Оприбуткування',
  writeOff: 'Списання',
  recount: 'Перерахунок',
  transfer: 'Переміщення',
}

export const writeOffReasons: Record<string, string> = {
  owner_draw: 'Вилучення власника товаром',
  own: 'На потреби магазину',
  defect: 'Брак',
  loss: 'Втрата',
  regrade: 'Пересортиця',
  other: 'Інше',
}

export function kindName(d: { entityType: string | null; kind: string | null }) {
  if (d.entityType === 'supplierReturn' || d.kind === 'back_from_provider') return 'Повернення постачальнику'
  if (d.entityType === 'stockOperation') return stockOperationNames[d.kind ?? ''] ?? 'Складська операція'
  if (d.entityType === 'invoice')
    return (
      {
        in: 'Прибуткова накладна',
        out: 'Видаткова накладна',
        comming: 'Оприбуткування',
        start: 'Початкові залишки',
        move: 'Переміщення',
        correct: 'Коригування',
        order: 'Замовлення',
        inventarization: 'Інвентаризація',
        writeoff: 'Списання',
      }[d.kind ?? ''] ?? d.kind
    )
  return (
    {
      receipt: 'Чек',
      customerReturn: 'Повернення',
      cashOrder: 'Касовий ордер',
      bankPayment: 'Банківський платіж',
      order: 'Замовлення',
      debtAdjustment: 'Коригування боргу',
    }[d.entityType ?? ''] ??
    d.entityType ??
    'Документ'
  )
}
export const statusNames: Record<string, string> = {
  active: 'Активний',
  deactivated: 'Деактивований',
  deleted: 'Видалений',
  draft: 'Чернетка',
  posted: 'Проведено',
  cancelled: 'Скасовано',
}

export const paymentNames: Record<string, string> = {
  unpaid: 'Без оплати',
  partial: 'Частково оплачено',
  settled: 'Закрито',
}
