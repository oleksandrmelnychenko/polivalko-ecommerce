import { SupplierFilter } from '@/shared/ui/SupplierFilter'
import { ActionIcon, Button, Menu, SegmentedControl, Select, Tooltip } from '@mantine/core'
import { useMediaQuery } from '@mantine/hooks'
import { IconAlertCircle, IconCalendar, IconCheck, IconDatabase, IconGitCompare, IconRefresh, IconShoppingCart, IconUsers } from '@tabler/icons-react'
import { lazy, Suspense, useCallback, useMemo, useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery, type ApiQueryStatus } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { notifySummaryStale } from '@/shared/lib/events'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import {
  getDashboard,
  getDashboardCustomers,
  getDashboardRequests,
  getDashboardSummary,
  getDocumentSales,
  getLatestOrders,
  getProductCounts,
  type CompareMode,
  type Dashboard,
} from '../api/dashboardApi'
import { DocumentKpis, DocumentSalesFeatures } from '../components/DocumentSalesReport'
import { DocumentProducts, type ProductSalesScope } from '../components/DocumentProducts'
import { DashboardSkeleton } from '../components/DashboardSkeleton'
import { DeliveryBreakdown, StatusBreakdown } from '../components/Breakdowns'
import { CompletionCard } from '../components/CompletionCard'
import { KpiList } from '../components/KpiList'
import { LatestOrders } from '../components/LatestOrders'
import { LowStock, TopProducts } from '../components/Rankings'
import { StockTurnover } from '../components/StockTurnover'
import { SalesChartCard } from '../components/SalesChartCard'
import { WorkQueue } from '../components/WorkQueue'

const LazyClientRecommendations = lazy(() =>
  import('../components/ClientRecommendations').then((m) => ({ default: m.ClientRecommendations })),
)
import {
  addDaysIso,
  alignPeriodToLatest,
  compareShortLabel,
  currentMonthRange,
  DEFAULT_PERIOD,
  defaultCompareForPreset,
  diffDaysInclusive,
  expectedCompareBounds,
  kyivTodayIso,
  nearestStockPeriod,
  readDashboardPeriod,
  shiftYearIso,
  shortDayMonthYear,
  trailingEmptyDays,
  type Metric,
  type PeriodPreset,
} from '../lib/insights'
import './dashboard.css'

const PRESET_OPTIONS = [
  { value: '7', label: '7 дн.' },
  { value: '30', label: '30 дн.' },
  { value: '90', label: '90 дн.' },
  { value: 'month', label: 'Цей місяць' },
  { value: 'year', label: 'Цей рік' },
  { value: 'custom', label: 'Інші дати' },
]

const COMPARE_OPTIONS: { value: CompareMode; label: string }[] = [
  { value: 'previous', label: 'Попередній період' },
  { value: 'yoy', label: 'Минулий рік' },
  { value: 'custom', label: 'Інший період' },
]

export function DashboardPage() {
  const [params, setParams] = useSearchParams()
  const isMobile = useMediaQuery('(max-width: 48em)', false)
  const period = useMemo(() => readDashboardPeriod(params), [params])
  const [metric, setMetric] = useState<Metric>('revenue')
  const [productScope, setProductScope] = useState<ProductSalesScope>('month_yoy')
  const { can } = usePermissions()
  const canOrders = can(PermissionKeys.Orders.View)
  const canRequests = can(PermissionKeys.Requests.View)
  const canCustomers = can(PermissionKeys.Customers.View)
  const canCatalog = can(PermissionKeys.Catalog.ViewProducts)
  const canDocuments = can(PermissionKeys.Analytics.ViewProducts) && can(PermissionKeys.Accounting.View)
  const documents = canDocuments && params.get('source') !== 'web'
  const supplier = canDocuments ? params.get('supplier') || undefined : undefined
  const forceSalesRefresh = useRef(false)
  const forceMonthRefresh = useRef(false)

  const rangeDays = period.isCustomRange ? diffDaysInclusive(period.from, period.to) : period.days
  const stockDays = nearestStockPeriod(rangeDays)

  // Default for "Продажі товарів": current month compared with the same month last year.
  const monthBounds = useMemo(() => currentMonthRange(), [])
  const sameAsMonthYoY =
    period.isCustomRange &&
    period.from === monthBounds.from &&
    period.to === monthBounds.to &&
    period.compare === 'yoy'
  const reuseMonthQuery = documents && sameAsMonthYoY && productScope === 'month_yoy'

  const needDashboardProducts = productScope === 'dashboard'
  const salesKey = JSON.stringify([
    supplier,
    period.isCustomRange ? period.from : null,
    period.isCustomRange ? period.to : period.days,
    period.compare,
    period.compare === 'custom' ? period.compareFrom : null,
    period.compare === 'custom' ? period.compareTo : null,
    needDashboardProducts,
  ])
  const sales = useApiQuery(
    'document-sales-' + salesKey,
    (signal) => {
      const force = forceSalesRefresh.current
      forceSalesRefresh.current = false
      return getDocumentSales(
        {
          supplier,
          days: period.isCustomRange ? undefined : period.days,
          from: period.isCustomRange ? period.from : undefined,
          to: period.isCustomRange ? period.to : undefined,
          compare: period.compare,
          compareFrom: period.compare === 'custom' ? period.compareFrom : undefined,
          compareTo: period.compare === 'custom' ? period.compareTo : undefined,
          compareProducts: needDashboardProducts,
          includeProducts: needDashboardProducts,
          refresh: force,
        },
        false,
        signal,
      )
    },
    { enabled: documents && !reuseMonthQuery, keepPrevious: false, staleTime: 120_000 },
  )

  const monthYoY = useApiQuery(
    `document-products-month-yoy:${monthBounds.from}:${monthBounds.to}:${supplier ?? ''}`,
    (signal) => {
      const force = forceMonthRefresh.current
      forceMonthRefresh.current = false
      return getDocumentSales(
        {
          supplier,
          from: monthBounds.from,
          to: monthBounds.to,
          compare: 'yoy',
          compareProducts: true,
          refresh: force,
        },
        false,
        signal,
      )
    },
    { enabled: documents && productScope === 'month_yoy', keepPrevious: false, staleTime: 120_000 },
  )
  const activeSalesQuery = reuseMonthQuery ? monthYoY : sales
  const report = documents && activeSalesQuery.status === 'ready' ? activeSalesQuery.data : undefined
  const dashboardProductsPending =
    productScope === 'dashboard' && sales.isFetching && (!report || report.products.length === 0)
  const productReport = productScope === 'month_yoy'
    ? (monthYoY.status === 'ready' ? monthYoY.data : undefined)
    : dashboardProductsPending
      ? undefined
      : report
  const productLoading = productScope === 'month_yoy' ? monthYoY.isLoading : sales.isLoading || dashboardProductsPending

  const webDashKey = JSON.stringify([
    supplier,
    period.isCustomRange ? period.from : null,
    period.isCustomRange ? period.to : period.days,
    period.compare,
    period.compare === 'custom' ? period.compareFrom : null,
    period.compare === 'custom' ? period.compareTo : null,
  ])
  const dashboard = useApiQuery(
    `dashboard:${webDashKey}`,
    (signal) =>
      getDashboard(
        {
          supplier,
          days: period.isCustomRange ? undefined : period.days,
          from: period.isCustomRange ? period.from : undefined,
          to: period.isCustomRange ? period.to : undefined,
          compare: period.compare,
          compareFrom: period.compare === 'custom' ? period.compareFrom : undefined,
          compareTo: period.compare === 'custom' ? period.compareTo : undefined,
        },
        signal,
      ),
    { keepPrevious: false, enabled: !documents, staleTime: 120_000 },
  )
  const loadingPeriod = documents ? activeSalesQuery.isLoading && !report : dashboard.isLoading && !dashboard.data
  // Share the 'console-summary' cache key with NavigationProvider to avoid duplicate summary requests.
  const summary = useApiQuery('console-summary', (signal) => getDashboardSummary(signal), { staleTime: 30_000 })
  const latest = useApiQuery('dashboard-latest', (signal) => getLatestOrders(signal), { enabled: canOrders, staleTime: 30_000 })
  const productCounts = useApiQuery('catalog-products-counts', (signal) => getProductCounts(signal), { enabled: canCatalog, staleTime: 60_000 })
  const customers = useApiQuery('dashboard-customers', (signal) => getDashboardCustomers(signal), { enabled: canCustomers, staleTime: 60_000 })
  const requests = useApiQuery('dashboard-requests', (signal) => getDashboardRequests(signal), { enabled: canRequests, staleTime: 60_000 })
  const totals = [
    { allowed: canCatalog, query: productCounts, count: productCounts.data?.all, label: 'Товарів у каталозі' },
    { allowed: canOrders, query: latest, count: latest.data?.totalItems, label: 'Замовлень із сайту' },
    { allowed: canCustomers, query: customers, count: customers.data?.totalItems, label: 'Покупців сайту' },
    { allowed: canRequests, query: requests, count: requests.data?.totalItems, label: 'Заявок на послуги' },
  ].filter((item) => item.allowed && item.query.status !== 'forbidden')

  const [draftRange, setDraftRange] = useState<{
    key: string
    from: string
    to: string
    compareFrom: string
    compareTo: string
  }>(() => ({
    key: `${period.from}|${period.to}|${period.compareFrom}|${period.compareTo}`,
    from: period.from,
    to: period.to,
    compareFrom: period.compareFrom,
    compareTo: period.compareTo,
  }))
  const periodDraftKey = `${period.from}|${period.to}|${period.compareFrom}|${period.compareTo}`
  const activeDraft =
    draftRange.key === periodDraftKey
      ? draftRange
      : {
          key: periodDraftKey,
          from: period.from,
          to: period.to,
          compareFrom: period.compareFrom,
          compareTo: period.compareTo,
        }
  const hasUnappliedDates =
    activeDraft.from !== period.from ||
    activeDraft.to !== period.to ||
    (period.compare === 'custom' && (activeDraft.compareFrom !== period.compareFrom || activeDraft.compareTo !== period.compareTo))

  function updateDraft(patch: Partial<Pick<typeof activeDraft, 'from' | 'to' | 'compareFrom' | 'compareTo'>>) {
    setDraftRange({ ...activeDraft, ...patch, key: periodDraftKey })
  }

  function applyDraftDates() {
    const isoRe = /^\d{4}-\d{2}-\d{2}$/
    if (!isoRe.test(activeDraft.from) || !isoRe.test(activeDraft.to)) return
    let nextFrom = activeDraft.from
    let nextTo = activeDraft.to
    if (nextFrom > nextTo) [nextFrom, nextTo] = [nextTo, nextFrom]
    if (nextTo > todayIso) nextTo = todayIso
    if (nextFrom > nextTo) nextFrom = nextTo
    if (diffDaysInclusive(nextFrom, nextTo) > 366) {
      const endMs = Date.parse(`${nextTo}T00:00:00Z`)
      nextFrom = new Date(endMs - 365 * 86_400_000).toISOString().slice(0, 10)
    }

    const hasCustomCompare =
      period.compare === 'custom' && isoRe.test(activeDraft.compareFrom) && isoRe.test(activeDraft.compareTo)
    let cmpFrom = activeDraft.compareFrom
    let cmpTo = activeDraft.compareTo
    if (hasCustomCompare) {
      if (cmpFrom > cmpTo) [cmpFrom, cmpTo] = [cmpTo, cmpFrom]
      if (cmpTo > todayIso) cmpTo = todayIso
      if (cmpFrom > cmpTo) cmpFrom = cmpTo
      if (diffDaysInclusive(cmpFrom, cmpTo) > 366) {
        const endMs = Date.parse(`${cmpTo}T00:00:00Z`)
        cmpFrom = new Date(endMs - 365 * 86_400_000).toISOString().slice(0, 10)
      }
    }

    const appliedFrom = period.preset === 'custom' ? nextFrom : period.from
    const appliedTo = period.preset === 'custom' ? nextTo : period.to
    const appliedCmpFrom = hasCustomCompare ? cmpFrom : period.compareFrom
    const appliedCmpTo = hasCustomCompare ? cmpTo : period.compareTo
    setDraftRange({
      key: `${appliedFrom}|${appliedTo}|${appliedCmpFrom}|${appliedCmpTo}`,
      from: appliedFrom,
      to: appliedTo,
      compareFrom: appliedCmpFrom,
      compareTo: appliedCmpTo,
    })

    setParams(
      (current) => {
        const next = new URLSearchParams(current)
        if (period.preset === 'custom') {
          next.delete('preset')
          next.delete('days')
          next.set('from', nextFrom)
          next.set('to', nextTo)
        }
        if (hasCustomCompare) {
          next.set('compare', 'custom')
          next.set('compareFrom', cmpFrom)
          next.set('compareTo', cmpTo)
        }
        return next
      },
      { replace: true },
    )
  }

  function setPreset(value: string) {
    const preset = value as PeriodPreset
    setParams(
      (current) => {
        const next = new URLSearchParams(current)
        next.delete('preset')
        next.delete('days')
        next.delete('from')
        next.delete('to')
        // Reset comparison to the natural default for the selected preset (e.g. YoY for Year/Month).
        if (current.get('compare') !== 'custom') {
          next.delete('compare')
          next.delete('compareFrom')
          next.delete('compareTo')
        }
        if (preset === '7' || preset === '30' || preset === '90') {
          if (preset !== String(DEFAULT_PERIOD)) next.set('days', preset)
        } else if (preset === 'month' || preset === 'year') {
          next.set('preset', preset)
        } else if (preset === 'custom') {
          next.set('from', period.from)
          next.set('to', period.to)
        }
        return next
      },
      { replace: true },
    )
  }

  function setCompareMode(value: string | null) {
    const mode: CompareMode = value === 'yoy' || value === 'custom' ? value : 'previous'
    setParams(
      (current) => {
        const next = new URLSearchParams(current)
        const naturalDefault = defaultCompareForPreset(period.preset, period.from, period.to)
        if (mode === 'custom') {
          next.set('compare', 'custom')
          if (!next.get('compareFrom')) next.set('compareFrom', shiftYearIso(period.from, -1))
          if (!next.get('compareTo')) next.set('compareTo', shiftYearIso(period.to, -1))
        } else {
          next.delete('compareFrom')
          next.delete('compareTo')
          if (mode === naturalDefault) next.delete('compare')
          else next.set('compare', mode)
        }
        return next
      },
      { replace: true },
    )
  }

  function refresh() {
    if (documents) {
      if (!reuseMonthQuery) {
        forceSalesRefresh.current = true
        sales.reload()
      }
      if (productScope === 'month_yoy') {
        forceMonthRefresh.current = true
        monthYoY.reload()
      }
    } else {
      dashboard.reload()
    }
    if (canOrders) latest.reload()
    if (canCatalog) productCounts.reload()
    if (canCustomers) customers.reload()
    if (canRequests) requests.reload()
    notifySummaryStale()
  }

  const setHeaderDialog = useCallback(
    (dialog: 'purchases' | 'recommendations' | null) => {
      setParams(
        (current) => {
          const next = new URLSearchParams(current)
          next.delete('purchases')
          next.delete('recommendations')
          if (dialog) next.set(dialog, '1')
          return next
        },
        { replace: true, preventScrollReset: true },
      )
    },
    [setParams],
  )
  const openPurchases = useCallback(() => setHeaderDialog('purchases'), [setHeaderDialog])
  const closePurchases = useCallback(() => setHeaderDialog(null), [setHeaderDialog])

  const todayIso = kyivTodayIso()
  const showDateStrip = period.preset === 'custom' || period.compare === 'custom'
  const trailingMissing =
    documents && report && report.through >= todayIso
      ? trailingEmptyDays(report.start, report.through, report.latest)
      : 0

  function alignToLatestDoc() {
    if (!report?.latest) return
    const aligned = alignPeriodToLatest(period, report.through, report.latest)
    setParams(
      (current) => {
        const next = new URLSearchParams(current)
        next.delete('preset')
        next.delete('days')
        next.set('from', aligned.from)
        next.set('to', aligned.to)
        const smartDefault = defaultCompareForPreset('custom', aligned.from, aligned.to)
        if (period.compare === 'custom') {
          next.set('compare', 'custom')
          if (aligned.compareFrom && aligned.compareTo) {
            next.set('compareFrom', aligned.compareFrom)
            next.set('compareTo', aligned.compareTo)
          }
        } else if (period.compare === smartDefault) {
          next.delete('compare')
        } else {
          next.set('compare', period.compare)
        }
        return next
      },
      { replace: true },
    )
  }

  const toolbarControls = (
    <>
      {documents && canCatalog && (
        <Tooltip label="План закупівель у постачальників">
          <Button
            className="dash-purchases-trigger"
            size="xs"
            radius="xl"
            variant="default"
            aria-label="План закупівель у постачальників"
            aria-haspopup="dialog"
            onClick={() => setHeaderDialog('purchases')}
          >
            <IconShoppingCart size={15} aria-hidden="true" />
            <span>Закупівлі</span>
          </Button>
        </Tooltip>
      )}
      {canDocuments && canCatalog && (
        <Tooltip label="Рекомендації клієнтам">
          <Button
            className="dash-recommendations-trigger"
            size="xs"
            radius="xl"
            variant="default"
            aria-label="Рекомендації клієнтам"
            aria-haspopup="dialog"
            onClick={() => setHeaderDialog('recommendations')}
          >
            <IconUsers size={15} aria-hidden="true" />
            <span>Рекомендації</span>
          </Button>
        </Tooltip>
      )}
      {canDocuments && (
        <Menu position="bottom-start">
          <Menu.Target>
            <Button
              className="dash-source"
              size="xs"
              radius="xl"
              variant="default"
              title={'Джерело даних: ' + (documents ? 'Каса й накладні' : 'Лише замовлення із сайту')}
              aria-label={'Джерело даних: ' + (documents ? 'Каса й накладні' : 'Лише замовлення із сайту')}
            >
              <IconDatabase size={15} aria-hidden="true" />
              <span>{documents ? 'Каса й накладні' : 'Лише сайт'}</span>
            </Button>
          </Menu.Target>
          <Menu.Dropdown>
            <Menu.Label>Які продажі показувати</Menu.Label>
            {[
              ['documents', 'Каса й накладні'],
              ['web', 'Лише замовлення із сайту'],
            ].map(([value, label]) => (
              <Menu.Item
                key={value}
                rightSection={(documents ? 'documents' : 'web') === value && <IconCheck size={14} />}
                onClick={() =>
                  setParams((current) => {
                    const next = new URLSearchParams(current)
                    next.set('source', value)
                    return next
                  })
                }
              >
                {label}
              </Menu.Item>
            ))}
            <Menu.Divider />
            <Menu.Item component={Link} to={'/analytics/reports?' + new URLSearchParams({
              preset: 'custom', from: period.from, to: period.to, ...(supplier ? { supplier } : {}),
            })}>
              Усі канали у звітах
            </Menu.Item>
          </Menu.Dropdown>
        </Menu>
      )}
    </>
  )

  const compareSelect = (
    <Select
      className="dash-compare-select"
      size="xs"
      radius="xl"
      aria-label="Порівняння періоду"
      leftSection={<IconGitCompare size={14} />}
      allowDeselect={false}
      value={period.compare}
      data={COMPARE_OPTIONS}
      onChange={setCompareMode}
    />
  )

  const refreshButton = (
    <Tooltip label="Оновити">
      <ActionIcon
        variant="default"
        size={30}
        aria-label="Оновити"
        loading={sales.isFetching || monthYoY.isFetching || dashboard.isFetching || summary.isFetching || totals.some((item) => item.query.isFetching)}
        onClick={refresh}
      >
        <IconRefresh size={15} stroke={1.7} />
      </ActionIcon>
    </Tooltip>
  )

  const sideQueueStack = (
    <div className="dash-side-stack">
      {(summary.isLoading || summary.data) && <WorkQueue summary={summary.data} canOrders={canOrders} canRequests={canRequests} />}
      {totals.length > 0 && (
        <section className="dash-card dash-totals-compact" aria-labelledby="dash-totals-title">
          <header className="dash-card-head">
            <h2 className="dash-card-title" id="dash-totals-title">
              Усього на сайті та в каталозі
            </h2>
          </header>
          <ul className="dash-totals-grid">
            {totals.map((item) => (
              <li key={item.label} className="dash-totals-cell">
                <span>{item.label}</span>
                <strong>{item.count != null ? item.count.toLocaleString('uk-UA') : '—'}</strong>
              </li>
            ))}
          </ul>
          {totals.some((item) => item.query.status === 'error') && (
            <p className="dash-muted" role="status">
              Частину показників не завантажено.{' '}
              <button
                className="dash-retry"
                type="button"
                onClick={() => totals.filter((item) => item.query.status === 'error').forEach((item) => item.query.reload())}
              >
                Повторити
              </button>
            </p>
          )}
        </section>
      )}
    </div>
  )

  return (
    <div className="dash-page">
      <PageHeader
        title="Дашборд"
        actions={
          <div className="dash-toolbar-actions">
            {!isMobile && toolbarControls}
            {!isMobile && <SegmentedControl size="xs" aria-label="Період" data={PRESET_OPTIONS} value={period.preset} onChange={setPreset} />}
            {!isMobile && compareSelect}
            {refreshButton}
          </div>
        }
      />
      {canDocuments && canCatalog && params.get('recommendations') === '1' && (
        <Suspense fallback={null}>
          <LazyClientRecommendations
            opened
            onClose={() => setHeaderDialog(null)}
            days={stockDays}
            setPeriod={setPreset}
          />
        </Suspense>
      )}

      <div className="dash-body">
        {isMobile && (
          <div className="dash-mobile-toolbar">
            <SegmentedControl className="dash-mobile-period" fullWidth size="xs" aria-label="Період" data={PRESET_OPTIONS} value={period.preset} onChange={setPreset} />
            <div className="dash-mobile-actions">
              {compareSelect}
              {toolbarControls}
            </div>
          </div>
        )}

        {canDocuments && <div className="supplier-filter-row">
          <SupplierFilter compact through={period.to} />
          {supplier && <span>{supplier === '__none__' ? 'Без визначеного постачальника на кінець періоду' : 'За останнім надходженням на кінець періоду кожного звіту'}</span>}
        </div>}
        {showDateStrip && (
          <form
            className="dash-period-bar"
            role="region"
            aria-label="Налаштування дат періоду"
            onSubmit={(event) => {
              event.preventDefault()
              applyDraftDates()
            }}
          >
            {period.preset === 'custom' && (
              <div className="dash-period-group">
                <span className="dash-period-tag">
                  <IconCalendar size={14} aria-hidden="true" />
                  Період
                </span>
                <AppDateInput
                  size="xs"
                  aria-label="Початок періоду"
                  value={activeDraft.from}
                  max={todayIso}
                  onChange={(value) => updateDraft({ from: value })}
                />
                <span className="dash-period-sep">—</span>
                <AppDateInput
                  size="xs"
                  aria-label="Кінець періоду"
                  value={activeDraft.to}
                  min={activeDraft.from}
                  max={todayIso}
                  onChange={(value) => updateDraft({ to: value })}
                />
              </div>
            )}
            {period.compare === 'custom' ? (
              <div className="dash-period-group">
                <span className="dash-period-tag">
                  <IconGitCompare size={14} aria-hidden="true" />
                  Порівняти з
                </span>
                <AppDateInput
                  size="xs"
                  aria-label="Початок періоду порівняння"
                  value={activeDraft.compareFrom}
                  max={todayIso}
                  onChange={(value) => updateDraft({ compareFrom: value })}
                />
                <span className="dash-period-sep">—</span>
                <AppDateInput
                  size="xs"
                  aria-label="Кінець періоду порівняння"
                  value={activeDraft.compareTo}
                  min={activeDraft.compareFrom}
                  max={todayIso}
                  onChange={(value) => updateDraft({ compareTo: value })}
                />
              </div>
            ) : (
              (() => {
                const cmp = expectedCompareBounds(
                  activeDraft.from,
                  activeDraft.to,
                  period.compare,
                  activeDraft.compareFrom,
                  activeDraft.compareTo,
                )
                return (
                  <span className="dash-period-hint">
                    Порівняння: <b>{compareShortLabel(period.compare, cmp.start, cmp.through)}</b>
                  </span>
                )
              })()
            )}
            <Button
              type="submit"
              size="compact-xs"
              variant={hasUnappliedDates ? 'filled' : 'default'}
              disabled={!hasUnappliedDates}
            >
              Застосувати
            </Button>
          </form>
        )}

        {loadingPeriod && (
          <div className="compact-metrics">
            {[1, 2, 3, 4].map((index) => (
              <DashboardSkeleton key={index} shape="metric" label="Завантаження показника за період" />
            ))}
          </div>
        )}
        {report && <DocumentKpis data={report} />}
        {documents && report && report.latest && trailingMissing >= 2 && (
          <div className="dash-freshness-bar" role="status">
            <span className="dash-freshness-text">
              <IconAlertCircle size={15} aria-hidden="true" />
              <span>
                Останній документ у періоді — <b>{shortDayMonthYear(report.latest)}</b> (за {trailingMissing} дн.{' '}
                {shortDayMonthYear(addDaysIso(report.latest, 1))}–{shortDayMonthYear(report.through)} документів ще немає, порівняння йде з повним періодом).
              </span>
            </span>
            <Button size="compact-xs" variant="default" onClick={alignToLatestDoc}>
              Порівняти до {shortDayMonthYear(report.latest)}
            </Button>
          </div>
        )}
        {!documents && dashboard.status === 'ready' && dashboard.data && <KpiList data={dashboard.data} />}

        {documents ? (
          <div className="dash-main-split">
            <div className="dash-main-chart">
              {activeSalesQuery.status === 'error' || activeSalesQuery.status === 'forbidden' ? (
                <PageState
                  kind={activeSalesQuery.status}
                  description={problemMessage(activeSalesQuery.problem, 'Не вдалося завантажити дані про продажі.')}
                  onRetry={activeSalesQuery.reload}
                />
              ) : report ? (
                <DocumentSalesFeatures data={report} metric={metric} onMetric={setMetric} />
              ) : (
                activeSalesQuery.isLoading && <DashboardSkeleton shape="chart" label="Завантаження даних про продажі" />
              )}
            </div>
            {sideQueueStack}
          </div>
        ) : (
          <div className="dash-main-split">
            <div className="dash-main-chart">
              {dashboard.status === 'error' || dashboard.status === 'forbidden' ? (
                <PageState
                  kind={dashboard.status}
                  description={problemMessage(
                    dashboard.problem,
                    dashboard.status === 'forbidden'
                      ? 'Недостатньо прав для перегляду показників.'
                      : 'Не вдалося завантажити показники.',
                  )}
                  onRetry={dashboard.reload}
                />
              ) : dashboard.isLoading && !dashboard.data ? (
                <DashboardSkeleton shape="chart" label="Завантаження графіка продажів" />
              ) : dashboard.status === 'ready' && dashboard.data ? (
                <SalesChartCard data={dashboard.data} metric={metric} onMetric={setMetric} />
              ) : null}
            </div>
            {sideQueueStack}
          </div>
        )}

        {!documents && dashboard.status === 'ready' && dashboard.data && (
          <div className="dash-feature-row">
            <CompletionCard statuses={dashboard.data.byStatus} />
            <DashboardInsights
              data={dashboard.data}
              status={dashboard.status}
              problem={dashboard.problem}
              dimmed={dashboard.isFetching && dashboard.data !== undefined}
              onRetry={dashboard.reload}
              canOrders={canOrders}
              canCatalog={canCatalog}
            />
          </div>
        )}

        {documents && (
          <div className="dash-grid is-even">
            {productLoading && !productReport ? (
              <DashboardSkeleton shape="report" label="Завантаження продажів товарів" />
            ) : productReport ? (
              <DocumentProducts
                key={`${productScope}:${productReport.start}:${productReport.through}`}
                data={productReport}
                scope={productScope}
                onScopeChange={setProductScope}
              />
            ) : monthYoY.status === 'error' ? (
              <PageState
                kind="error"
                description={problemMessage(monthYoY.problem, 'Не вдалося завантажити продажі товарів за поточний місяць.')}
                onRetry={monthYoY.reload}
              />
            ) : null}
            {canCatalog && (
              <StockTurnover
                key={supplier}
                supplier={supplier}
                days={stockDays}
                purchasesOpen={params.get('purchases') === '1' && params.get('recommendations') !== '1'}
                openPurchases={openPurchases}
                closePurchases={closePurchases}
              />
            )}
          </div>
        )}

        {report && report.excluded > 0 && (
          <p className="dash-muted" role="status">
            Не враховано в підсумках: {report.excluded.toLocaleString('uk-UA')} документів (чернетки, скасовані, без суми або не в грн).
          </p>
        )}

        {!documents && canOrders ? (
          <LatestOrders
            items={latest.data?.items}
            status={latest.status}
            problem={latest.problem}
            isLoading={latest.isLoading}
            isFetching={latest.isFetching}
            onRetry={latest.reload}
          />
        ) : null}
      </div>
    </div>
  )
}

type InsightsProps = {
  data: Dashboard | undefined
  status: ApiQueryStatus
  problem: unknown
  dimmed: boolean
  onRetry: () => void
  canOrders: boolean
  canCatalog: boolean
}

function DashboardInsights({ data, status, problem, dimmed, onRetry, canOrders, canCatalog }: InsightsProps) {
  if (status === 'forbidden') return <PageState kind="forbidden" description={problemMessage(problem, 'Недостатньо прав для перегляду показників.')} />
  if (status === 'error') return <PageState kind="error" description={problemMessage(problem, 'Не вдалося завантажити показники.')} onRetry={onRetry} />
  if (status === 'loading') {
    return (
      <div className="dash-insights">
        <div className="dash-grid is-even">
          <DashboardSkeleton label="Завантаження статусів замовлень" />
          <DashboardSkeleton label="Завантаження способів доставки" />
        </div>
      </div>
    )
  }
  if (!data) return <PageState kind="empty" />

  return (
    <div className="dash-insights" data-fetching={dimmed || undefined}>
      <div className="dash-grid is-even">
        <StatusBreakdown data={data} canOrders={canOrders} />
        <DeliveryBreakdown data={data} />
      </div>
      <div className="dash-grid is-even">
        <TopProducts data={data} canOpen={canCatalog} />
        <LowStock data={data} canOpen={canCatalog} />
      </div>
    </div>
  )
}
