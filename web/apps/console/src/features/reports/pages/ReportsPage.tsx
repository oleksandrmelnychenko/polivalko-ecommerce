import { ActionIcon, Box, Tooltip } from '@mantine/core'
import { IconRefresh } from '@tabler/icons-react'
import { useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { kyivDay } from '@/shared/lib/kyivTime'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { getSalesReport } from '../api/reportsApi'
import { ReportBreakdowns } from '../components/ReportBreakdowns'
import { ReportFilters } from '../components/ReportFilters'
import { ReportKpis } from '../components/ReportKpis'
import { ReportTrendSection } from '../components/ReportTrendSection'
import {
  buildReportSearchParams,
  parseReportParams,
  pickSingleDay,
  type ReportChannel,
  type ReportQueryState,
} from '../lib/reportPeriod'
import './reports.css'

const TITLE = 'Звіти'

export function ReportsPage() {
  const [params, setParams] = useSearchParams()
  const { can } = usePermissions()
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
  const query = useApiQuery(`sales-report:${queryKey}`, () => getSalesReport(requestState), {
    keepPrevious: true,
  })

  const report = query.data
  const dimmed = query.isFetching && report !== undefined

  function updateState(next: ReportQueryState, replace = true) {
    setParams(buildReportSearchParams(next), { replace, preventScrollReset: true })
  }

  function handleSelectDay(isoDay: string) {
    const picked = pickSingleDay(isoDay, kyivDay(new Date()))
    updateState({ ...requestState, ...picked, from: undefined, to: undefined }, false)
  }

  function handleSelectChannel(channel: ReportChannel) {
    updateState({ ...requestState, channel })
  }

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
            {updatedTime ? (
              <span className="rep-asof" title={`Дані станом на ${updatedTime}`}>
                <Box component="span" visibleFrom="lg">Оновлено · </Box>
                {updatedTime}
              </span>
            ) : null}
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
          state={requestState}
          report={report}
          canAccounting={canAccounting}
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
            description={problemMessage(query.problem, 'Не вдалося завантажити звіт продажів.')}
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
