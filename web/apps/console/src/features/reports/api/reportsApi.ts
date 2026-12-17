import type { components } from '@polivalko/shared/api/schema'
import { api } from '@/shared/api/client'
import type { ReportQueryState } from '../lib/reportPeriod'

type Schemas = components['schemas']

export type MoneyDto = Schemas['MoneyDto']
export type SalesReport = Schemas['SalesReportDto'] & {
  latestSaleDate?: string | null
  unconfirmedOnlineOrders?: number
  draftOutgoingInvoices?: number
}
export type SalesReportKpis = Schemas['SalesReportKpisDto']
export type SalesReportDay = Schemas['SalesReportDayDto']
export type SalesReportHour = Schemas['SalesReportHourDto']
export type SalesReportChannel = Schemas['SalesReportChannelDto']
export type SalesReportPaymentMethod = Schemas['SalesReportPaymentMethodDto']
export type SalesReportOrderStatus = Schemas['SalesReportOrderStatusDto']
export type SalesReportTopProduct = Schemas['SalesReportTopProductDto']

export function moneyAmount(value: MoneyDto | null | undefined): number {
  if (value == null) return 0
  return Number(value.value)
}

export function moneyAmountOrNull(value: MoneyDto | null | undefined): number | null {
  if (value == null) return null
  return Number(value.value)
}

export function getSalesReport(state: ReportQueryState, signal?: AbortSignal) {
  return api.GET('/api/v1/console/reports/sales', {
    params: {
      query: {
        preset: state.preset,
        ...(state.preset === 'day' && state.date ? { date: state.date } : {}),
        ...(state.preset === 'custom' && state.from && state.to ? { from: state.from, to: state.to } : {}),
        compare: state.compare,
        channel: state.channel,
        supplier: state.supplier,
      },
    },
    cache: 'no-store',
    signal,
  })
}
