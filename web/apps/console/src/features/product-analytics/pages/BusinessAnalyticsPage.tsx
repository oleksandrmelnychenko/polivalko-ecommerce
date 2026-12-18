import { SupplierDeltaExport } from '../components/SupplierDeltaExport'
import { SupplierFilter } from '@/shared/ui/SupplierFilter'
import { DOCUMENTS_PATH, DocumentLink } from '@/shared/ui/DocumentLink'
import { Button, CloseButton, Loader, Popover, SegmentedControl, Select, TextInput, Tooltip } from '@mantine/core'
import { IconAdjustmentsHorizontal, IconBuildingWarehouse, IconCategory, IconChartLine, IconChartPie, IconCoins, IconFileInvoice, IconReceiptRefund, IconRefresh, IconReportMoney, IconSearch, IconWallet } from '@tabler/icons-react'
import { lazy, Suspense, useEffect, useEffectEvent, useMemo, useRef, useState, type ReactNode } from 'react'
import { useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { invalidateApiCache, useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { kyivDay } from '@/shared/lib/kyivTime'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { PageHeader } from '@/shared/ui/PageHeader'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { AnalyticsChart } from '../components/AnalyticsChart'
import { AnalyticsCard } from '../components/AnalyticsCard'
import { formatValue as fmt } from '../components/BusinessForecast'

const AssortmentReport = lazy(() =>
  import('../components/AssortmentReport').then((m) => ({ default: m.AssortmentReport })),
)
const AnnualInvoices = lazy(() =>
  import('../components/AnnualInvoices').then((m) => ({ default: m.AnnualInvoices })),
)
const WinterSales = lazy(() =>
  import('../components/WinterSales').then((m) => ({ default: m.WinterSales })),
)
const SalesOffers = lazy(() =>
  import('../components/SalesOffers').then((m) => ({ default: m.SalesOffers })),
)
const TurnoverForecast = lazy(() =>
  import('../components/TurnoverForecast').then((m) => ({ default: m.TurnoverForecast })),
)
const BuyerMarkets = lazy(() =>
  import('../components/BuyerMarkets').then((m) => ({ default: m.BuyerMarkets })),
)
const DemandForecastReport = lazy(() =>
  import('../components/DemandForecastReport').then((m) => ({ default: m.DemandForecastReport })),
)
const YoyDynamicsTab = lazy(() =>
  import('../components/yoy/YoyDynamicsTab').then((m) => ({ default: m.YoyDynamicsTab })),
)

const tabFallback = (
  <section className="pa-card ba-report-feedback">
    <div role="status">
      <Loader size={16} />
      Завантаження розділу…
    </div>
  </section>
)
import {
  readBusiness,
  writeBusiness,
  type BusinessReport,
  type DocumentRow,
  type Paged,
  type Projection,
  type Run,
} from '../api/businessAnalytics'
import { FORECAST_SORTS, nextReportParams } from '../lib/reportParams'
import './product-analytics.css'
import './business-analytics.css'

function ProductSearch({ value, onSearch, placeholder, showLabel = true }: { value: string; onSearch: (value: string) => void; placeholder?: string; showLabel?: boolean }) {
  const search = useDebouncedSearch(value, onSearch, 300)
  return (
    <TextInput
      className="ba-search-field"
      size="sm"
      radius="xl"
      label={showLabel ? 'Пошук товару' : undefined}
      aria-label="Пошук товару"
      placeholder={placeholder ?? 'Назва або артикул…'}
      maxLength={120}
      leftSection={<IconSearch size={15} stroke={1.7} />}
      rightSection={
        search.text ? (
          <CloseButton size="sm" aria-label="Очистити пошук" onClick={search.clear} />
        ) : null
      }
      value={search.text}
      onChange={(event) => search.changeText(event.currentTarget.value)}
      onKeyDown={(event) => {
        if (event.key === 'Enter') search.flush()
      }}
    />
  )
}

function Grid({ headings, children }: { headings: string[]; children: ReactNode }) {
  return (
    <div className="ba-table">
      <table>
        <thead>
          <tr>
            {headings.map((h) => (
              <th key={h}>{h}</th>
            ))}
          </tr>
        </thead>
        <tbody>{children}</tbody>
      </table>
    </div>
  )
}
function Pager({ total, page, pageSize = 40, change }: { total: number; page: number; pageSize?: number; change: (n: number) => void }) {
  const effectiveSize = pageSize > 0 ? pageSize : 40
  return total > effectiveSize || page > 1 ? (
    <div className="ba-controls ba-pager">
      <Button variant="default" disabled={page <= 1} onClick={() => change(page - 1)}>
        Назад
      </Button>
      <span>
        {page} / {Math.max(1, Math.ceil(total / effectiveSize))}
      </span>
      <Button variant="default" disabled={page * effectiveSize >= total} onClick={() => change(page + 1)}>
        Далі
      </Button>
    </div>
  ) : null
}
const runLabel: Record<string, string> = {
  waiting: 'Очікує оновлення',
  queued: 'У черзі',
  running: 'Оновлюємо дані…',
  ready: 'Дані актуальні',
  error: 'Помилка оновлення',
}

let lastWritableUpdated: string | null = null
const formatHryvnia = (v: number) => `${fmt(v)} ₴`

const kpiDefinitions = [
  {
    key: 'gross',
    title: 'Валовий обсяг продажів',
    hint: 'Усі проведені накладні та чеки за період до вирахування повернень.',
    icon: IconWallet,
  },
  {
    key: 'returns',
    title: 'Сума повернень',
    hint: 'Сума проведених повернень покупців за вибраний період.',
    icon: IconReceiptRefund,
  },
  {
    key: 'net',
    title: 'Чистий обсяг продажів',
    hint: 'Валовий обсяг продажів за вирахуванням суми повернень.',
    icon: IconCoins,
  },
  {
    key: 'profit',
    title: 'Валовий прибуток',
    hint: 'Різниця між оборотом і собівартістю лише для товарів із відомою закупівельною ціною.',
    icon: IconReportMoney,
  },
  {
    key: 'coverage',
    title: 'Частка продажів із відомою собівартістю',
    hint: 'Частка суми продажів, для якої відома закупівельна ціна товарів.',
    icon: IconChartPie,
  },
] as const

export function BusinessAnalyticsPage() {
  const location = useLocation()
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  const [message, setMessage] = useState('')
  const [submitting, setSubmitting] = useState(false)
  const awaitingSnapshot = useRef(false)
  const [metric, setMetric] = useState<'net' | 'profit'>('net')
  const [showDocs, setShowDocs] = useState(false)
  const [filtersOpen, setFiltersOpen] = useState(false)
  const [docPage, setDocPage] = useState(1)
  const [snapshotEpoch, setSnapshotEpoch] = useState(0)
  const { can } = usePermissions()
  const rawTab = params.get('tab') ?? 'overview'
  const tab = rawTab === 'turnover-forecast' ? 'forecast' : rawTab
  const canViewAccounting = can(PermissionKeys.Accounting.View)
  const canViewYoy = canViewAccounting && can(PermissionKeys.Catalog.ViewProducts)
  const tabItems = [
    { value: 'overview', label: 'Оборот і прибуток' },
    ...(canViewYoy ? [{ value: 'yoy', label: 'Динаміка рік до року' }, { value: 'supplier-delta', label: 'Постачальники · Excel' }] : []),
    ...(canViewAccounting ? [{ value: 'invoices', label: 'Звірка документів' }] : []),
    ...(canViewAccounting ? [{ value: 'markets', label: 'Покупці й географія' }] : []),
    ...(canViewAccounting
      ? [
          { value: 'winter', label: 'Зимові продажі' },
          { value: 'offers', label: 'Комерційні пропозиції' },
        ]
      : []),
    { value: 'assortment', label: 'Товари й сезонність' },
    { value: 'forecast', label: 'Прогноз обороту' },
    { value: 'demand', label: 'Попит і закупівлі' },
  ]
  const usesSnapshot = !['invoices', 'forecast', 'markets', 'winter', 'offers', 'supplier-delta'].includes(tab)
  const usesReport = usesSnapshot && tab !== 'yoy'
  const period = new URLSearchParams()
  const sharedReportKeys =
    tab === 'overview'
      ? ['from', 'to', 'org', 'store', 'supplier', 'category', 'categoryId', 'product', 'pageSize', 'limit']
      : ['from', 'to', 'org', 'store', 'supplier', 'category', 'categoryId', 'product', 'pageSize', 'limit', 'search', 'sort']
  for (const name of sharedReportKeys) {
    const value = params.get(name)
    if (value) period.set(name, value)
  }
  const reportParams = new URLSearchParams(period)
  const assortmentPage = params.get('page')
  if (tab === 'assortment' && assortmentPage && assortmentPage !== '1') reportParams.set('page', assortmentPage)
  const rawForecastSort = (params.get('sort') ?? '').trim().toLowerCase()
  const forecastSort = rawForecastSort && FORECAST_SORTS.has(rawForecastSort) ? rawForecastSort : ''
  const forecastParams = new URLSearchParams()
  for (const name of ['kind', 'org', 'store', 'supplier', 'category', 'categoryId', 'product', 'page', 'pageSize', 'limit', 'search']) {
    const value = params.get(name)
    if (value) forecastParams.set(name, value)
  }
  if (forecastSort) forecastParams.set('sort', forecastSort)
  const docParams = new URLSearchParams(period)
  const originParam = params.get('origin')
  if (originParam) docParams.set('origin', originParam)
  docParams.set('page', String(docPage))
  const status = useApiQuery('business-run', (signal) => readBusiness<Run>('status', '', signal), {
    enabled: usesSnapshot,
    staleTime: 15_000,
  })
  // Fire status and report/forecast in parallel on cold load (avoiding a sequential status->report waterfall).
  // When local snapshot rebuilds advance `status.data.updated`, the effect below invalidates and reloads.
  const todayKey = useMemo(() => kyivDay(new Date()), [])
  const reportKey = reportParams.toString()
  const report = useApiQuery(
    `ba-report:${reportKey}|${todayKey}`,
    (signal) => readBusiness<BusinessReport>('report', reportKey, signal),
    {
      keepPrevious: false,
      enabled: usesReport && tab !== 'demand',
      staleTime: 180_000,
    },
  )
  const forecastKey = forecastParams.toString()
  const forecast = useApiQuery(
    `ba-forecast:${forecastKey}|${todayKey}`,
    (signal) => readBusiness<Projection>('forecast', forecastKey, signal),
    {
      enabled: tab === 'demand',
      keepPrevious: false,
      staleTime: 180_000,
    },
  )
  const docKey = docParams.toString()
  const docs = useApiQuery(
    `ba-docs:${docKey}|${todayKey}`,
    (signal) => readBusiness<Paged<DocumentRow>>('documents', docKey, signal),
    {
      enabled: showDocs && can(PermissionKeys.Accounting.View) && tab !== 'demand' && usesReport,
      staleTime: 180_000,
    },
  )
  const reloadStatus = status.reload
  const reloadReport = report.reload
  const reloadForecast = forecast.reload
  const reloadDocs = docs.reload
  const currentUpdated = status.data?.updated ?? null
  const runState = status.data?.state
  const rebuilding = runState === 'running' || runState === 'queued'
  const publishSnapshot = useEffectEvent(() => {
    invalidateApiCache('ba-report:')
    invalidateApiCache('ba-forecast:')
    invalidateApiCache('ba-docs:')
    invalidateApiCache('ba-yoy:')
    setSnapshotEpoch((n) => n + 1)
    if (tab === 'demand') reloadForecast()
    else if (usesReport) {
      reloadReport()
      if (showDocs) reloadDocs()
    }
  })
  // A refresh may finish in the POST or be queued. Only reload the active view
  // once the status request confirms publication, including the first snapshot.
  useEffect(() => {
    if (!usesSnapshot || submitting || status.isFetching || status.status !== 'ready') return
    if (runState === 'error') awaitingSnapshot.current = false
    if (runState !== 'ready' || !currentUpdated) return
    const prev = lastWritableUpdated
    lastWritableUpdated = currentUpdated
    const manual = awaitingSnapshot.current
    awaitingSnapshot.current = false
    if (manual || (prev !== null && prev !== currentUpdated)) publishSnapshot()
  }, [currentUpdated, runState, status.isFetching, status.status, submitting, usesSnapshot])
  useEffect(() => {
    if (!usesSnapshot || submitting) return undefined
    const interval = setInterval(
      () => {
        if (document.visibilityState !== 'hidden') reloadStatus()
      },
      rebuilding ? 3000 : 30000,
    )
    return () => clearInterval(interval)
  }, [rebuilding, reloadStatus, submitting, usesSnapshot])

  function update(changes: Record<string, string>) {
    setParams(nextReportParams(params, tab, changes), { replace: true })
    setDocPage(1)
  }
  const assortment = tab === 'assortment'
  const reportFailed = report.status === 'error' || report.status === 'forbidden'
  const r = reportFailed ? undefined : report.data
  const f = forecast.data
  const view = tab === 'demand' ? f : r
  const query = tab === 'demand' ? forecast : report
  const currentFrom = params.get('from') ?? r?.start ?? ''
  const currentTo = params.get('to') ?? r?.end ?? ''
  const filterKeys =
    tab === 'demand'
      ? ['org', 'store', 'supplier', 'category', 'product', 'search', 'sort']
      : tab === 'overview'
        ? ['from', 'to', 'org', 'store', 'supplier', 'category', 'product']
        : ['from', 'to', 'org', 'store', 'supplier', 'category', 'product', 'search', 'sort']
  const hasActiveFilters = filterKeys.some((key) => params.has(key))
  const activeFilterCount =
    (tab !== 'demand' && (params.has('from') || params.has('to')) ? 1 : 0) +
    ['org', 'store', 'supplier', 'category', 'product'].filter((key) => params.has(key)).length +
    (tab === 'demand' && params.has('search') ? 1 : 0)
  const resetAllFilters = () =>
    update(
      tab === 'demand'
        ? { org: '', store: '', supplier: '', category: '', product: '', search: '', sort: '' }
        : { from: '', to: '', org: '', store: '', supplier: '', category: '', product: '', search: '', sort: '' },
    )
  const optionLabels = useMemo(() => {
    const opts = view?.options
    return {
      store: new Map((opts?.store ?? []).map((x) => [x.value, x.label])),
      org: new Map((opts?.org ?? []).map((x) => [x.value, x.label])),
      category: new Map((opts?.category ?? []).map((x) => [x.value, x.label])),
    }
  }, [view?.options])
  const label = (key: 'store' | 'org' | 'category', id: string) => optionLabels[key].get(id) ?? id
  const overviewChartPoints = useMemo(
    () =>
      (r?.months ?? []).map((m) => ({
        label: m.month,
        axisLabel: m.month,
        value: m.current?.[metric] ?? null,
        previous: m.previous?.[metric] ?? null,
      })),
    [metric, r?.months],
  )
  const changePage = (n: number) => update({ page: String(n) })
  const title = 'Бізнес-аналітика'
  async function refresh() {
    setSubmitting(true)
    setMessage('')
    try {
      await writeBusiness('refresh')
      awaitingSnapshot.current = true
      reloadStatus()
    } catch (e) {
      setMessage(e instanceof Error ? e.message : 'Помилка оновлення')
    } finally {
      setSubmitting(false)
    }
  }
  const oldestYear = r?.options.years.at(-1)
  const yearValue =
    r &&
    oldestYear != null &&
    r.options.years.length > 1 &&
    r.start === `${oldestYear}-01-01` &&
    r.end === r.asOf
      ? 'all'
      : r &&
          r.start.endsWith('-01-01') &&
          (r.end.endsWith('-12-31') || r.end === r.asOf) &&
          r.start.slice(0, 4) === r.end.slice(0, 4)
        ? r.start.slice(0, 4)
        : 'custom'
  const runStateLabel = status.data?.state ? runLabel[status.data.state] : undefined
  const runUpdatedDate = status.data?.updated ? new Date(status.data.updated) : null
  const runUpdatedFull =
    runUpdatedDate && !Number.isNaN(runUpdatedDate.getTime())
      ? runUpdatedDate.toLocaleString('uk-UA', { timeZone: 'Europe/Kyiv' })
      : null
  const runUpdatedShort =
    runUpdatedDate && !Number.isNaN(runUpdatedDate.getTime())
      ? runUpdatedDate.toLocaleTimeString('uk-UA', { hour: '2-digit', minute: '2-digit', timeZone: 'Europe/Kyiv' })
      : null
  const runStatusText = [runStateLabel, runUpdatedFull, status.data?.error, message]
    .map((part) => (typeof part === 'string' ? part.trim() : ''))
    .filter(Boolean)
    .join(' · ')
  const runStatusCompact = [runStateLabel, runUpdatedShort]
    .map((part) => (typeof part === 'string' ? part.trim() : ''))
    .filter(Boolean)
    .join(' · ')
  const isRunError = runState === 'error' || Boolean(status.data?.error) || Boolean(message.trim())
  const headerRunStatus =
    usesSnapshot && runStatusText && !isRunError ? (
      <Tooltip label={runStatusText} openDelay={250}>
        <span role="status" className="ba-run-state ba-run-state--header" data-state={status.data?.state}>
          <span className="ba-run-state-text">{message.trim() || runStatusCompact || runStatusText}</span>
        </span>
      </Tooltip>
    ) : null
  const inlineRunError =
    usesSnapshot && runStatusText && isRunError ? (
      <p role="alert" className="ba-run-state ba-run-state--error" data-state="error">
        {runStatusText}
      </p>
    ) : null
  const canRefresh = usesSnapshot && can(PermissionKeys.Accounting.Edit)
  const headerActions =
    headerRunStatus || canRefresh ? (
      <>
        {headerRunStatus}
        {canRefresh ? (
          <Tooltip
            label={runStatusText ? `Перерахувати аналітику за актуальними документами · ${runStatusText}` : 'Перерахувати аналітику за актуальними документами'}
            openDelay={350}
          >
            <Button
              radius="xl"
              variant="default"
              leftSection={<IconRefresh size={16} stroke={1.7} />}
              aria-label="Оновити аналітичні дані"
              loading={submitting}
              disabled={rebuilding || submitting || status.isFetching}
              onClick={refresh}
            >
              Оновити дані
            </Button>
          </Tooltip>
        ) : null}
      </>
    ) : undefined
  const sectionSelect = (
    <Select
      className="ba-section-select"
      size="xs"
      radius="xl"
      allowDeselect={false}
      checkIconPosition="right"
      aria-label="Розділ аналітики"
      data={tabItems}
      value={tab}
      onChange={(val) => {
        if (!val) return
        setFiltersOpen(false)
        update({ tab: val, horizon: '' })
      }}
    />
  )
  return (
    <>
      <PageHeader title={title} actions={headerActions} />
      <div
        className="pa-page ba-page"
        data-yoy={tab === 'yoy' ? 'true' : undefined}
        data-report-content={usesReport || undefined}
        data-assortment={assortment || undefined}
      >
        <div className="pa-report">
          {!(['yoy', 'supplier-delta'].includes(tab) && canViewYoy) && !(tab === 'winter' && canViewAccounting) && !(tab === 'offers' && canViewAccounting) && !(tab === 'markets' && canViewAccounting) && (
          <div className="ba-toolbar">
            {sectionSelect}
            {view && usesReport && (
              <Popover
                opened={filtersOpen}
                onChange={setFiltersOpen}
                width={340}
                position="bottom-start"
                shadow="md"
                withinPortal
                trapFocus={false}
                closeOnClickOutside
                middlewares={{ shift: { crossAxis: true, padding: 8 } }}
              >
                <Popover.Target>
                  <Button
                    className="app-filter-popover-btn"
                    size="xs"
                    radius="xl"
                    variant={filtersOpen || activeFilterCount > 0 ? 'filled' : 'default'}
                    aria-expanded={filtersOpen}
                    leftSection={<IconAdjustmentsHorizontal size={14} stroke={1.7} />}
                    rightSection={activeFilterCount > 0 ? <span className="app-filter-toggle-count">{activeFilterCount}</span> : null}
                    onClick={() => setFiltersOpen((v) => !v)}
                  >
                    Фільтри
                  </Button>
                </Popover.Target>
                <Popover.Dropdown className="app-filter-popover-dropdown ba-filters-popover">
                  <div className="ba-filters-popover-head">
                    <span className="ba-filters-popover-title">Фільтри звіту</span>
                    {hasActiveFilters && (
                      <Button size="compact-xs" variant="subtle" onClick={resetAllFilters}>
                        Очистити
                      </Button>
                    )}
                  </div>
                  <div className="ba-filters-popover-body">
                    {tab !== 'demand' && r && (
                      <>
                        <Select
                          size="xs"
                          radius="xl"
                          allowDeselect={false}
                          label="Рік"
                          comboboxProps={{ withinPortal: false }}
                          value={yearValue}
                          data={[
                            { value: 'custom', label: 'Довільний період' },
                            ...(r.options.years.length > 1 ? [{ value: 'all', label: 'Уся історія' }] : []),
                            ...r.options.years.map((y) => ({ value: String(y), label: String(y) })),
                          ]}
                          onChange={(y) => {
                            if (!y || y === 'custom') return
                            if (y === 'all') update({ from: r.options.years.at(-1) + '-01-01', to: r.asOf })
                            else update({ from: y + '-01-01', to: y === r.asOf.slice(0, 4) ? r.asOf : y + '-12-31' })
                          }}
                        />
                        <div className="ba-filters-popover-dates">
                          <AppDateInput
                            size="xs"
                            radius="xl"
                            label="Від"
                            value={currentFrom}
                            max={currentTo || r.asOf}
                            popoverProps={{ withinPortal: false }}
                            onChange={(nextFrom) => {
                              if (nextFrom && currentTo && nextFrom > currentTo) {
                                update({ from: currentTo, to: nextFrom })
                              } else {
                                update({ from: nextFrom })
                              }
                            }}
                          />
                          <AppDateInput
                            size="xs"
                            radius="xl"
                            label="До"
                            value={currentTo}
                            min={currentFrom || undefined}
                            max={r.asOf}
                            popoverProps={{ withinPortal: false }}
                            onChange={(nextTo) => {
                              if (currentFrom && nextTo && nextTo < currentFrom) {
                                update({ from: nextTo, to: currentFrom })
                              } else {
                                update({ to: nextTo })
                              }
                            }}
                          />
                        </div>
                      </>
                    )}
                    {(['org', 'store', 'category'] as const).map((k, i) => (
                      <Select
                        key={k}
                        size="xs"
                        radius="xl"
                        searchable
                        clearable
                        filter={smartOptionsFilter}
                        comboboxProps={{ withinPortal: false }}
                        label={['Організація', 'Склад', 'Категорія'][i]}
                        placeholder="Усі"
                        nothingFoundMessage="Нічого не знайдено"
                        value={params.get(k) || null}
                        data={view.options?.[k] ?? []}
                        onChange={(val) => update({ [k]: val ?? '', product: '' })}
                      />
                    ))}
                    {canViewAccounting && (
                      <SupplierFilter
                        through={tab === 'demand' ? f?.asOf : currentTo}
                        withinPortal={false}
                        onChange={(supplier) => update({ supplier, product: '' })}
                      />
                    )}
                    {tab !== 'overview' && !assortment && (
                      <ProductSearch key={tab} value={params.get('search') ?? ''} onSearch={(search) => update({ search })} />
                    )}
                    {params.get('product') && (
                      <Button size="xs" variant="default" onClick={() => update({ product: '' })}>
                        Скинути вибір товару
                      </Button>
                    )}
                  </div>
                </Popover.Dropdown>
              </Popover>
            )}
            {view && usesReport && params.get('product') && (
              <Button size="xs" radius="xl" variant="default" onClick={() => update({ product: '' })}>
                Скинути вибір товару
              </Button>
            )}
            {canViewAccounting && (['invoices', 'forecast'].includes(tab) || (usesReport && !view && !query.isFetching)) && (
              <div className="supplier-filter-row">
                <SupplierFilter
                  through={
                    tab === 'forecast'
                      ? undefined
                      : tab === 'invoices'
                        ? (params.get('year') || todayKey.slice(0, 4)) + '-12-31'
                        : params.get('to') ?? undefined
                  }
                  compact
                />
                {params.has('supplier') && tab === 'invoices' && 'Звірка охоплює повні документи з товарами постачальника.'}
              </div>
            )}
          </div>
          )}
          {assortment && inlineRunError}
          <Suspense fallback={tabFallback}>
            {tab === 'supplier-delta' && (canViewYoy
              ? <SupplierDeltaExport sectionSelect={sectionSelect} today={todayKey} />
              : <p>Для експорту потрібен доступ до обліку й каталогу товарів.</p>)}
            {tab === 'yoy' &&
              (canViewYoy ? (
                <YoyDynamicsTab refreshNonce={snapshotEpoch} sectionSelect={sectionSelect} />
              ) : (
                <p>Для перегляду динаміки рік до року потрібен доступ до облікових документів і каталогу товарів.</p>
              ))}
            {tab === 'invoices' && (can(PermissionKeys.Accounting.View)
              ? <AnnualInvoices /> : <p>Для звірки потрібен доступ до облікових документів.</p>)}
            {tab === 'winter' && (can(PermissionKeys.Accounting.View) ? <WinterSales sectionSelect={sectionSelect} /> : <p>Потрібен доступ до обліку.</p>)}
            {tab === 'offers' && (can(PermissionKeys.Accounting.View) ? <SalesOffers sectionSelect={sectionSelect} /> : <p>Потрібен доступ до обліку.</p>)}
            {tab === 'forecast' && <TurnoverForecast />}
            {tab === 'markets' && (can(PermissionKeys.Accounting.View)
              ? <BuyerMarkets sectionSelect={sectionSelect} /> : <p>Для перегляду географії та продажів покупцям потрібен доступ до обліку.</p>)}
          </Suspense>
          {!assortment && inlineRunError}
          {!view && usesReport && (
            <section className="pa-card ba-report-feedback">
              <div role={query.isFetching ? 'status' : 'alert'}>
                {query.isFetching ? <><Loader size={16} />{tab === 'demand' ? 'Розраховуємо прогноз попиту та закупівель…' : 'Завантаження аналітики…'}</>
                  : <MetricLabel icon={IconFileInvoice}>{query.problem?.title ?? 'Не вдалося завантажити аналітичний звіт'}</MetricLabel>}
              </div>
              {!query.isFetching && <Button variant="default" size="xs" leftSection={<IconRefresh size={15} />}
                onClick={() => { query.reload(); reloadStatus() }}>Повторити завантаження</Button>}
            </section>
          )}
          {view && usesReport && (
            <>
              {tab === 'overview' && r && (
                <>
                  {/* The previous figures stay on screen while a new selection loads; say that they are being replaced. */}
                  {report.isFetching && <section className="pa-card ba-report-feedback">
                    <div role="status"><Loader size={16} />Оновлюємо показники за новим вибором…</div></section>}
                  <div className="ba-kpis ba-overview-metrics">
                    {kpiDefinitions.map(({ key, title: label, hint, icon }) => {
                      const value = r.summary[key]
                      return (
                        <div className="pa-card" key={key}>
                          <MetricLabel icon={icon} hint={hint}>{label}</MetricLabel>
                          <strong>{fmt(key === 'coverage' && value != null ? value * 100 : value)}
                            {value != null && <small>{key === 'coverage' ? '%' : '₴'}</small>}
                          </strong>
                        </div>
                      )
                    })}
                  </div>
                  <AnalyticsCard
                    title={<MetricLabel icon={IconChartLine}>Оборот і прибуток за місяцями</MetricLabel>}
                    description="Зелений стовпчик показує вибраний період, сірий — ті самі дати минулого року. Прибуток пораховано лише за товарами з відомою собівартістю; частку продажів із відомою собівартістю за кожен місяць вказано в таблиці."
                  >
                    <SegmentedControl
                      aria-label="Показник графіка"
                      value={metric}
                      data={[
                        { value: 'net', label: 'Чистий обсяг продажів' },
                        { value: 'profit', label: 'Валовий прибуток' },
                      ]}
                      onChange={(v) => setMetric(v === 'profit' ? 'profit' : 'net')}
                    />
                    <AnalyticsChart
                      label="Порівняння з минулим роком, грн"
                      variant="bars"
                      format={formatHryvnia}
                      points={overviewChartPoints}
                    />
                    <Grid headings={['Місяць', 'Чистий обсяг продажів, грн', 'Минулий рік, грн', 'Зміна, грн', 'Валовий прибуток, грн', 'Із собівартістю, %']}>
                      {r.months.map((m) => (
                        <tr key={m.month}>
                          <td>{m.month}</td>
                          <td>{fmt(m.current?.net)}</td>
                          <td>{fmt(m.previous?.net)}</td>
                          <td>{fmt(m.current && m.previous ? m.current.net - m.previous.net : null)}</td>
                          <td>{fmt(m.current?.profit)}</td>
                          <td>{fmt(m.current?.coverage == null ? null : m.current.coverage * 100)}</td>
                        </tr>
                      ))}
                    </Grid>
                  </AnalyticsCard>
                  <div className="ba-pair">
                    {(['category', 'store'] as const).map((k, i) => (
                      <AnalyticsCard key={k} title={<MetricLabel icon={i ? IconBuildingWarehouse : IconCategory}>{i ? 'Продажі за складами' : 'Продажі за категоріями'}</MetricLabel>}>
                        {r.contributions[k].length === 0 ? <p role="status">За вибраний період продажів немає.</p> : <Grid headings={[i ? 'Склад' : 'Категорія', 'Чистий обсяг продажів, грн', 'Документів']}>
                          {r.contributions[k].map((v) => (
                            <tr
                              key={v.id}
                              className="app-row-clickable"
                              onClick={(event) => {
                                if (event.target instanceof HTMLElement && event.target.closest('a, button, input')) return
                                update({ [k]: v.id })
                              }}
                            >
                              <td>
                                <button type="button" onClick={() => update({ [k]: v.id })}>{label(k, v.id)}</button>
                              </td>
                              <td className="app-money">{fmt(v.net)}</td>
                              <td className="app-number">{v.documents}</td>
                            </tr>
                          ))}
                        </Grid>}
                      </AnalyticsCard>
                    ))}
                  </div>
                  <AnalyticsCard
                    title={<MetricLabel icon={IconFileInvoice}>Історія та повнота документів</MetricLabel>}
                    description="Кількість місяців із документами за всю історію вибраних товарів і складів. Якщо в окремих місяцях бракує даних, це впливає на підсумки й прогноз."
                  >
                    <Grid headings={['Рік', 'Склад', 'Чистий обсяг продажів, грн', 'Місяці з даними', 'Документів', 'Із розбіжностями']}>
                      {r.coverage.map((x) => (
                        <tr key={x.year + x.store}>
                          <td>{x.year}</td>
                          <td>{label('store', x.store)}</td>
                          <td className="app-money">{fmt(x.net)}</td>
                          <td className="app-number">{x.months} / {x.expected ?? 12}</td>
                          <td className="app-number">{x.documents}</td>
                          <td className="app-number">{x.mismatches}</td>
                        </tr>
                      ))}
                    </Grid>
                    <p>
                      Усього в обліку: чеків до накладних — {r.diagnostics.linkedReceipts ?? 0} · замовлень із сайту, врахованих у накладних —{' '}
                      {r.diagnostics.linkedWebLines ?? 0} · непідтверджених документів —{' '}
                      {r.diagnostics.unverifiedDocuments ?? 0} · рядків із помилками — {r.diagnostics.invalidLines ?? 0}
                    </p>
                  </AnalyticsCard>
                </>
              )}
              {assortment && r && (
                <Suspense fallback={tabFallback}>
                  <AssortmentReport report={r} loading={report.isFetching} selectedProduct={params.get('product')}
                    selectProduct={product => update({ product })} pager={<Pager {...r.products} change={changePage} />}
                    sort={params.get('sort') ?? ''} onSort={sort => update({ sort })}
                    search={<ProductSearch showLabel={false} value={params.get('search') ?? ''} onSearch={search => update({ search })} placeholder="Назва або артикул…" />} />
                </Suspense>
              )}
              {tab === 'demand' && f && (
                <Suspense fallback={tabFallback}>
                  <DemandForecastReport
                    forecast={f}
                    kind={params.get('kind') ?? 'sku'}
                    sort={forecastSort}
                    hasSearch={Boolean(params.get('search')?.trim())}
                    loading={forecast.isFetching}
                    error={forecast.status === 'error' || forecast.status === 'forbidden'}
                    reload={forecast.reload}
                    edit={can(PermissionKeys.Accounting.Edit) && status.data?.policiesWritable === true}
                    update={update}
                  />
                </Suspense>
              )}
              {tab !== 'demand' && can(PermissionKeys.Accounting.View) && (
                <AnalyticsCard title={<MetricLabel icon={IconFileInvoice}>Документи за період</MetricLabel>} actions={
                  <Button variant="default" aria-expanded={showDocs} onClick={() => setShowDocs(!showDocs)}>
                    {showDocs ? 'Згорнути документи' : 'Показати документи'}
                  </Button>
                }>
                  {showDocs &&
                    (docs.data ? (
                      <>
                        {!docs.data.rows.length && <p role="status">Документів за цими фільтрами немає.</p>}
                        {docs.data.rows.length > 0 && <Grid
                          headings={[
                            'Документ',
                            'Дата',
                            'Сума вибраних позицій, грн',
                            'Сума документа, грн',
                            'Розбіжність із рядками, грн',
                          ]}
                        >
                          {docs.data.rows.map((d) => {
                            const isAccounting = d.origin === 'accounting'
                            return (
                              <tr
                                key={d.id}
                                className={isAccounting ? 'app-row-clickable' : undefined}
                                onClick={
                                  isAccounting
                                    ? (event) => {
                                        if (event.target instanceof HTMLElement && event.target.closest('a, button, input')) return
                                        navigate(DOCUMENTS_PATH + '/' + encodeURIComponent(d.id), {
                                          state: { documentBackground: location },
                                        })
                                      }
                                    : undefined
                                }
                              >
                                <td>
                                  {isAccounting ? (
                                    <DocumentLink id={d.id}>{d.number}</DocumentLink>
                                  ) : (
                                    d.number
                                  )}
                                </td>
                                <td>{d.day}</td>
                                <td className="app-money">{fmt(d.selected)}</td>
                                <td className="app-money">{fmt(d.recorded)}</td>
                                <td className="app-number">{fmt(d.difference)}</td>
                              </tr>
                            )
                          })}
                        </Grid>}
                        <Pager {...docs.data} change={setDocPage} />
                      </>
                    ) : (
                      docs.status === 'loading' ? <p role="status">Завантаження документів…</p> :
                        <p role="alert">{docs.problem?.title ?? 'Не вдалося завантажити документи.'}{' '}
                          <Button size="xs" variant="default" onClick={docs.reload}>Повторити</Button></p>
                    ))}
                </AnalyticsCard>
              )}
            </>
          )}
        </div>
      </div>
    </>
  )
}
