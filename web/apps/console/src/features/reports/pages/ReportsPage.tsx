import { ActionIcon, Button, Tooltip } from '@mantine/core'
import { IconCalendarEvent, IconInfoCircle, IconRefresh } from '@tabler/icons-react'
import { useCallback, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { kyivDay } from '@/shared/lib/kyivTime'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { getSalesReport, moneyAmount, type SalesReport } from '../api/reportsApi'
import { ReportBreakdowns } from '../components/ReportBreakdowns'
import { ReportFilters } from '../components/ReportFilters'
import { ReportKpis } from '../components/ReportKpis'
import { ReportTrendSection } from '../components/ReportTrendSection'
import {
  buildReportSearchParams,
  formatDayFull,
  formatDayShort,
  numberFormat,
  parseReportParams,
  pickSingleDay,
  type ReportChannel,
  type ReportQueryState,
} from '../lib/reportPeriod'
import { SupplierLinks } from '../components/SupplierLinks'
import './reports.css'

const TITLE = 'Звіти'

export function ReportsPage() {
  const [params, setParams] = useSearchParams()
  const { can } = usePermissions()
  const [linkRevision, setLinkRevision] = useState(0)
  const canAccounting = can(PermissionKeys.Accounting.View)
  const canOrders = can(PermissionKeys.Orders.View)
  const canCatalog = can(PermissionKeys.Catalog.ViewProducts)

  const today = kyivDay(new Date())
  const state = parseReportParams(params, today)
  const effectiveChannel: ReportChannel =
    !canAccounting && (state.channel === 'pos' || state.channel === 'wholesale') ? 'all' : state.channel
  const requestState: ReportQueryState =
    effectiveChannel === state.channel ? state : { ...state, channel: effectiveChannel }

  const queryKey = JSON.stringify(requestState)
  const query = useApiQuery(`sales-report:${queryKey}`, (signal) => getSalesReport(requestState, signal), {
    keepPrevious: false,
    staleTime: 60_000,
  })

  const report: SalesReport | undefined = query.data
  const dimmed = query.isFetching && report !== undefined

  const updateState = useCallback(
    (next: ReportQueryState, replace = true) => {
      setParams(buildReportSearchParams(next), { replace, preventScrollReset: true })
    },
    [setParams],
  )

  const handleSelectDay = useCallback(
    (isoDay: string) => {
      const nowToday = kyivDay(new Date())
      const picked = pickSingleDay(isoDay, nowToday)
      setParams(
        (prev) => {
          const cur = parseReportParams(prev, nowToday)
          const channel: ReportChannel =
            !canAccounting && (cur.channel === 'pos' || cur.channel === 'wholesale') ? 'all' : cur.channel
          return buildReportSearchParams({ ...cur, channel, ...picked, from: undefined, to: undefined })
        },
        { replace: false, preventScrollReset: true },
      )
    },
    [canAccounting, setParams],
  )

  const handleSelectLast30Days = useCallback(() => {
    const nowToday = kyivDay(new Date())
    setParams(
      (prev) => {
        const cur = parseReportParams(prev, nowToday)
        const channel: ReportChannel =
          !canAccounting && (cur.channel === 'pos' || cur.channel === 'wholesale') ? 'all' : cur.channel
        return buildReportSearchParams({ ...cur, channel, preset: 'last_30d', date: undefined, from: undefined, to: undefined })
      },
      { replace: false, preventScrollReset: true },
    )
  }, [canAccounting, setParams])

  const handleSelectChannel = useCallback(
    (channel: ReportChannel) => {
      const nowToday = kyivDay(new Date())
      setParams(
        (prev) => {
          const cur = parseReportParams(prev, nowToday)
          return buildReportSearchParams({ ...cur, channel })
        },
        { replace: true, preventScrollReset: true },
      )
    },
    [setParams],
  )

  const updatedTime = report?.asOfUtc
    ? new Date(report.asOfUtc).toLocaleTimeString('uk-UA', {
        hour: '2-digit',
        minute: '2-digit',
        timeZone: 'Europe/Kyiv',
      })
    : null

  return (
    <div className="rep-page">
      <PageHeader
        title={TITLE}
        actions={
          <div className="rep-header-actions">
            {canAccounting && can(PermissionKeys.Accounting.Edit) && can(PermissionKeys.Analytics.ViewProducts) && report && (
              <SupplierLinks from={report.from} to={report.to} disabled={query.isFetching} onChanged={() => {
                setLinkRevision(revision => revision + 1)
                query.reload()
              }} />
            )}
            <Tooltip label={updatedTime ? `Оновити звіт (оновлено о ${updatedTime})` : 'Оновити звіт'}>
              <ActionIcon
                variant="default"
                radius="xl"
                aria-label="Оновити звіт"
                loading={query.isFetching}
                onClick={query.reload}
              >
                <IconRefresh size={16} stroke={1.7} />
              </ActionIcon>
            </Tooltip>
          </div>
        }
      />

      <div className="rep-body">
        <ReportFilters
          key={linkRevision}
          state={requestState}
          report={report}
          canAccounting={canAccounting}
          canFilterSupplier={canAccounting && can(PermissionKeys.Analytics.ViewProducts)}
          isFetching={query.isFetching}
          onChange={(next) => updateState(next)}
        />

        {query.status === 'forbidden' ? (
          <PageState
            kind="forbidden"
            description={problemMessage(query.problem, 'Недостатньо прав для перегляду цього звіту.')}
          />
        ) : query.status === 'error' && !report ? (
          <PageState
            kind="error"
            description={problemMessage(query.problem, 'Не вдалося завантажити звіт про продажі.')}
            onRetry={query.reload}
          />
        ) : query.isLoading && !report ? (
          <ReportsSkeleton />
        ) : report ? (
          <div className="rep-content" data-fetching={dimmed || undefined}>
            {query.status === 'error' ? (
              <div className="rep-inline-error" role="alert">
                <span>{problemMessage(query.problem, 'Не вдалося оновити дані звіту.')}</span>
                <button type="button" className="rep-inline-action" onClick={query.reload}>
                  Повторити
                </button>
              </div>
            ) : null}

            {!query.isFetching ? (
              <ZeroSalesBanner
                report={report}
                preset={requestState.preset}
                canOrders={canOrders}
                canAccounting={canAccounting}
                onSelectDay={handleSelectDay}
                onSelectLast30Days={handleSelectLast30Days}
              />
            ) : null}

            <ReportKpis report={report} />
            <ReportTrendSection report={report} onSelectDay={handleSelectDay} />
            <ReportBreakdowns
              report={report}
              canOrders={canOrders}
              canCatalog={canCatalog}
              onSelectChannel={handleSelectChannel}
            />
          </div>
        ) : (
          <PageState kind="empty" title="Немає даних для звіту" description="Спробуйте обрати інший період або канал." />
        )}
      </div>
    </div>
  )
}

function ZeroSalesBanner({
  report,
  preset,
  canOrders,
  canAccounting,
  onSelectDay,
  onSelectLast30Days,
}: {
  report: SalesReport
  preset: ReportQueryState['preset']
  canOrders: boolean
  canAccounting: boolean
  onSelectDay: (isoDay: string) => void
  onSelectLast30Days: () => void
}) {
  const isZero =
    moneyAmount(report.current.netRevenue) === 0 &&
    report.current.orders === 0 &&
    moneyAmount(report.current.grossRevenue) === 0
  if (!isZero) return null

  const hasLatestField = report.latestSaleDate !== undefined
  const latestSaleDate = typeof report.latestSaleDate === 'string' && report.latestSaleDate ? report.latestSaleDate : null
  const unconfirmed = report.unconfirmedOnlineOrders ?? 0
  const drafts = report.draftOutgoingInvoices ?? 0
  const hasOlderSale = Boolean(latestSaleDate && latestSaleDate < report.from)
  const hasNoSalesEver = hasLatestField && latestSaleDate === null

  if (!hasOlderSale && unconfirmed <= 0 && drafts <= 0 && !hasNoSalesEver) return null

  return (
    <aside className="rep-zero-banner" role="status">
      <div className="rep-zero-main">
        <span className="rep-zero-text">
          {hasOlderSale ? (
            <IconCalendarEvent size={16} stroke={1.7} aria-hidden="true" />
          ) : (
            <IconInfoCircle size={16} stroke={1.7} aria-hidden="true" />
          )}
          <span>
            {hasOlderSale && latestSaleDate ? (
              <>
                За обраний період продажів немає · Останній продаж:{' '}
                <strong>{formatDayFull(latestSaleDate)}</strong>
              </>
            ) : hasNoSalesEver && unconfirmed <= 0 && drafts <= 0 ? (
              'За цим каналом ще не було жодного продажу.'
            ) : (
              'За обраний період підтверджених продажів немає.'
            )}
          </span>
        </span>

        {unconfirmed > 0 || drafts > 0 ? (
          <div className="rep-zero-notes">
            {unconfirmed > 0 ? (
              canOrders ? (
                <Link className="rep-zero-link" to="/sales/orders">
                  Замовлень сайту в очікуванні (нові та неоплачені): {numberFormat.format(unconfirmed)}
                </Link>
              ) : (
                <span className="rep-zero-stat">
                  Замовлень сайту в очікуванні (нові та неоплачені): {numberFormat.format(unconfirmed)}
                </span>
              )
            ) : null}
            {drafts > 0 ? (
              canAccounting ? (
                <Link className="rep-zero-link" to="/sales/outgoing">
                  Чернеток видаткових накладних (ще не проведені): {numberFormat.format(drafts)}
                </Link>
              ) : (
                <span className="rep-zero-stat">
                  Чернеток видаткових накладних (ще не проведені): {numberFormat.format(drafts)}
                </span>
              )
            ) : null}
          </div>
        ) : null}
      </div>

      {hasOlderSale && latestSaleDate ? (
        <div className="rep-zero-actions">
          <Button
            size="compact-xs"
            radius="xl"
            variant="light"
            color="brand"
            onClick={() => onSelectDay(latestSaleDate)}
          >
            Перейти до {formatDayShort(latestSaleDate)}
          </Button>
          {preset !== 'last_30d' ? (
            <Button size="compact-xs" radius="xl" variant="default" onClick={onSelectLast30Days}>
              Останні 30 днів
            </Button>
          ) : null}
        </div>
      ) : null}
    </aside>
  )
}

function ReportsSkeleton() {
  return (
    <div className="rep-skeleton" aria-busy="true" aria-label="Завантаження звіту">
      <div className="rep-kpis">
        {[1, 2, 3, 4].map((index) => (
          <div key={index} className="rep-card rep-skeleton-tile">
            <span className="rep-shimmer rep-shimmer-title" />
            <span className="rep-shimmer rep-shimmer-value" />
            <span className="rep-shimmer rep-shimmer-line" />
          </div>
        ))}
      </div>
      <div className="rep-card rep-skeleton-chart">
        <span className="rep-shimmer rep-shimmer-title" />
        <div className="rep-shimmer-bars" aria-hidden="true">
          {[42, 68, 54, 86, 61, 74, 48, 92, 65, 58].map((h, i) => (
            <span key={i} className="rep-shimmer" style={{ height: `${h}%` }} />
          ))}
        </div>
      </div>
      <div className="rep-breakdowns-grid">
        {[1, 2].map((index) => (
          <div key={index} className="rep-card rep-skeleton-card">
            <span className="rep-shimmer rep-shimmer-title" />
            <span className="rep-shimmer rep-shimmer-line" />
            <span className="rep-shimmer rep-shimmer-line" />
            <span className="rep-shimmer rep-shimmer-line" />
          </div>
        ))}
      </div>
    </div>
  )
}
